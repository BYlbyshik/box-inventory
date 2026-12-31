using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace BoxInventory.Windows;

internal sealed record Item(string Id, string Name, int Quantity, string? Photo);
internal sealed record Box(string Id, string Name, string Place, List<Item> Items);

internal sealed class Catalog(string cache) : IMeshJournal
{
    internal const int RecordLimit = 7 * 1024 * 1024;
    internal static readonly string AppData = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BoxInventory");
    private static readonly Regex NamePattern = new(
        @"^boxinv-sync-v1-([a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12})\.bin$", RegexOptions.CultureInvariant);
    private readonly string _folder = Path.Combine(AppData, cache);
    private readonly object _gate = new();
    private IReadOnlyList<Box>? _cached;
    private long _clock;

    internal static bool IsRecord(string name) => NamePattern.IsMatch(name);
    internal static string CacheFor(string key) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32];

    internal async Task<IReadOnlyList<Box>> Pull(CloudStorage cloud, CancellationToken stop)
    {
        Directory.CreateDirectory(_folder);
        foreach (var (name, id) in await cloud.List(stop))
        {
            if (!IsRecord(name)) continue;
            if (File.Exists(Path.Combine(_folder, name))) continue;
            byte[] data = await cloud.Download(id, stop);
            stop.ThrowIfCancellationRequested();
            try { AcceptRecord(NamePattern.Match(name).Groups[1].Value, data); }
            catch (Exception error) when (cloud is PortalCloud && error is JsonException or InvalidDataException
                or FormatException or KeyNotFoundException or InvalidOperationException)
            {
                throw new PortalIssue(PortalStep.Download, "Не удалось прочитать файл из DocSpace",
                    "Проверьте целостность файлов базы и обновите приложение на всех устройствах.");
            }
        }
        return Read();
    }

    internal IReadOnlyList<Box> Read()
    {
        lock (_gate) return Load();
    }

    public IReadOnlyCollection<string> Ids()
    {
        lock (_gate)
        {
            if (!Directory.Exists(_folder)) return [];
            return Directory.EnumerateFiles(_folder, "boxinv-sync-v1-*.bin")
                .Select(path => NamePattern.Match(Path.GetFileName(path)))
                .Where(match => match.Success).Select(match => match.Groups[1].Value).ToArray();
        }
    }

    private string RecordPath(string id) => MeshProtocol.IsId(id) ? Path.Combine(_folder, $"boxinv-sync-v1-{id}.bin")
        : throw new InvalidDataException("Некорректный ID изменения.");

    public byte[] ReadRecord(string id)
    {
        lock (_gate) return File.ReadAllBytes(RecordPath(id));
    }

    public void AcceptRecord(string id, byte[] payload)
    {
        lock (_gate)
        {
            string path = RecordPath(id);
            if (File.Exists(path)) return;
            if (payload.Length > RecordLimit) throw new InvalidDataException("Слишком большой файл синхронизации.");
            using JsonDocument record = JsonDocument.Parse(payload);
            CheckRecord(record.RootElement, Path.GetFileName(path));
            Directory.CreateDirectory(_folder);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(payload);
                    file.Flush(flushToDisk: true);
                }
                try { File.Move(temporary, path); }
                catch (IOException) when (File.Exists(path)) { }
                _clock = Math.Max(_clock, record.RootElement.GetProperty("clock").GetInt64());
                _cached = null;
            }
            finally { File.Delete(temporary); }
        }
    }

    internal string SaveBox(Box? original, string name, string place)
    {
        lock (_gate)
        {
            var boxes = Load();
            string id = original?.Id ?? Guid.NewGuid().ToString();
            if (original != null && !boxes.Any(box => box.Id == id)) throw new InvalidDataException("Коробка недоступна.");
            if (original == null || original.Name != name || original.Place != place)
                Append(new() { ["box"] = id, ["name"] = name, ["place"] = place });
            return id;
        }
    }

    internal void SaveItem(string boxId, Item? original, string name, int quantity, bool removePhoto, byte[]? photo)
    {
        lock (_gate)
        {
            Box box = Load().FirstOrDefault(candidate => candidate.Id == boxId)
                ?? throw new InvalidDataException("Коробка недоступна.");
            Item? current = box.Items.FirstOrDefault(item => item.Id == original?.Id);
            int delta = quantity - (original?.Quantity ?? 0);
            int oldQuantity = current?.Quantity ?? 0;
            int newQuantity = Math.Clamp(oldQuantity + delta, 0, 999999);
            if (newQuantity == 0 && current == null) return;
            var change = new Dictionary<string, object?>
            {
                ["box"] = box.Id, ["item"] = original?.Id ?? Guid.NewGuid().ToString()
            };
            if (newQuantity != oldQuantity) change["delta"] = newQuantity - oldQuantity;
            if (newQuantity > 0)
            {
                if (current == null || original?.Name != name) change["name"] = name;
                if (removePhoto) change["photo"] = "";
                if (photo != null)
                {
                    change["photo"] = Guid.NewGuid().ToString();
                    change["image"] = Convert.ToBase64String(photo);
                }
            }
            if (change.Count > 2) Append(change);
        }
    }

    internal async Task DeleteBoxAsync(Box expected, CloudStorage? cloud, CancellationToken stop)
    {
        if (cloud != null) await Pull(cloud, stop);
        string id = Guid.NewGuid().ToString();
        byte[] record;
        lock (_gate)
        {
            stop.ThrowIfCancellationRequested();
            Box? current = Load().FirstOrDefault(candidate => candidate.Id == expected.Id);
            if (current == null) throw new InvalidOperationException("Коробка уже удалена.");
            if (current.Name != expected.Name || current.Place != expected.Place || !current.Items.SequenceEqual(expected.Items))
                throw new InvalidOperationException("Коробка изменилась. Проверьте содержимое и подтвердите удаление заново.");

            // Older v1 readers require name and place on every box event.
            record = Encode(id, new() { ["box"] = current.Id, ["deleted"] = true, ["name"] = "Коробка удалена", ["place"] = "" });
            if (cloud == null)
            {
                AcceptRecord(id, record);
                return;
            }
        }
        // Windows does not queue cloud writes. Wait for the server to acknowledge this event.
        await cloud.UploadDeletion(Path.GetFileName(RecordPath(id)), record, stop);
        AcceptRecord(id, record);
    }

    private byte[] Encode(string id, Dictionary<string, object?> change) =>
        JsonSerializer.SerializeToUtf8Bytes(new { version = 1, id, clock = checked(_clock + 1), @event = change });

    private void Append(Dictionary<string, object?> change)
    {
        string id = Guid.NewGuid().ToString();
        AcceptRecord(id, Encode(id, change));
    }

    private IReadOnlyList<Box> Load()
    {
        if (_cached != null) return _cached;
        if (!Directory.Exists(_folder)) return [];
        var records = new List<Change>();
        var deleted = new HashSet<string>();
        foreach (string path in Directory.EnumerateFiles(_folder, "boxinv-sync-v1-*.bin"))
        {
            if (!IsRecord(Path.GetFileName(path))) continue;
            using var input = File.OpenRead(path);
            using var record = JsonDocument.Parse(input);
            JsonElement root = record.RootElement;
            CheckRecord(root, Path.GetFileName(path), validatePhoto: false);
            _clock = Math.Max(_clock, root.GetProperty("clock").GetInt64());
            JsonElement change = root.GetProperty("event");
            if (change.TryGetProperty("deleted", out _))
            {
                deleted.Add(change.GetProperty("box").GetString()!);
                continue;
            }
            string? photoId = OptionalString(change, "photo");
            if (!string.IsNullOrEmpty(photoId))
            {
                if (!Guid.TryParseExact(photoId, "D", out _)) throw new InvalidDataException("Неверный ID фотографии.");
                string destination = Path.Combine(_folder, photoId + ".jpg");
                if (!File.Exists(destination))
                {
                    byte[] image = change.GetProperty("image").GetBytesFromBase64();
                    if (image.Length is < 4 or > 4 * 1024 * 1024 || image[0] != 255 || image[1] != 216)
                        throw new InvalidDataException("Некорректная фотография.");
                    string temporary = destination + ".tmp";
                    try
                    {
                        File.WriteAllBytes(temporary, image);
                        File.Move(temporary, destination, true);
                    }
                    finally { File.Delete(temporary); }
                }
            }
            records.Add(new Change(root.GetProperty("id").GetString()!, root.GetProperty("clock").GetInt64(),
                change.GetProperty("box").GetString()!, OptionalString(change, "item"), OptionalString(change, "name"),
                OptionalString(change, "place"), change.TryGetProperty("delta", out JsonElement increment)
                    ? increment.GetInt32() : 0, photoId, change.TryGetProperty("seed", out JsonElement seed) && seed.GetBoolean()));
        }
        var boxes = new Dictionary<string, Box>();
        var items = new Dictionary<string, ItemState>();
        foreach (Change change in records.OrderBy(entry => entry.Clock).ThenBy(entry => entry.Id, StringComparer.Ordinal))
        {
            // Even a later offline edit must not recreate a deleted ID.
            if (deleted.Contains(change.Box)) continue;
            if (change.Item == null)
            {
                if (!change.Seed || !boxes.ContainsKey(change.Box))
                    boxes[change.Box] = new Box(change.Box, change.Name!, change.Place!, []);
                continue;
            }
            if (!items.TryGetValue(change.Item, out var item))
            {
                item = new ItemState(change.Box, change.Item);
                items.Add(change.Item, item);
            }
            if (change.Seed && item.Name != null) continue;
            item.Quantity += change.Delta;
            if (change.Name != null) item.Name = change.Name;
            if (change.Photo != null) item.Photo = change.Photo.Length == 0 ? null : change.Photo;
        }
        foreach (ItemState item in items.Values.Reverse())
        {
            if (item.Quantity > 0 && item.Name != null && boxes.TryGetValue(item.Box, out var box))
                box.Items.Add(new Item(item.Id, item.Name, (int)Math.Min(item.Quantity, 999999), item.Photo));
        }
        return _cached = boxes.Values.Reverse().ToList();
    }

    internal Image? ImageFor(string? id)
    {
        if (!Guid.TryParseExact(id, "D", out _)) return null;
        string path = Path.Combine(_folder, id + ".jpg");
        if (!File.Exists(path)) return null;
        using FileStream input = File.OpenRead(path);
        using Image original = Image.FromStream(input);
        if (original.Width > 4096 || original.Height > 4096) return null;
        return new Bitmap(original);
    }

    private static void CheckRecord(JsonElement record, string name, bool validatePhoto = true)
    {
        if (record.GetProperty("version").GetInt32() != 1
            || NamePattern.Match(name).Groups[1].Value != record.GetProperty("id").GetString()
            || record.GetProperty("clock").GetInt64() <= 0)
            throw new InvalidDataException("Некорректный файл синхронизации.");
        JsonElement change = record.GetProperty("event");
        var id = change.GetProperty("box").GetString();
        string? item = OptionalString(change, "item");
        if (id == null || !MeshProtocol.IsId(id) || (item != null && !MeshProtocol.IsId(item)))
            throw new InvalidDataException("Некорректный ID в записи.");
        string? title = OptionalString(change, "name");
        if (change.TryGetProperty("deleted", out JsonElement deleted)
            && (deleted.ValueKind != JsonValueKind.True || change.EnumerateObject().Count() != 4
                || item != null || title == null || OptionalString(change, "place") == null))
            throw new InvalidDataException("Некорректная запись удаления коробки.");
        if (item == null && (title == null || OptionalString(change, "place") is not { Length: <= 120 })
            || title != null && (title.Trim().Length == 0 || title.Length > 100))
            throw new InvalidDataException("Некорректное название.");
        if (change.TryGetProperty("delta", out JsonElement quantity) && quantity.GetInt32() is < -999999 or > 999999)
            throw new InvalidDataException("Некорректное количество.");
        string? photo = OptionalString(change, "photo");
        if (photo is { Length: > 0 })
        {
            if (!MeshProtocol.IsId(photo)) throw new InvalidDataException("Некорректный ID фотографии.");
            if (validatePhoto)
            {
                byte[] image = change.GetProperty("image").GetBytesFromBase64();
                if (image.Length is < 4 or > 4 * 1024 * 1024 || image[0] != 255 || image[1] != 216)
                    throw new InvalidDataException("Некорректная фотография.");
            }
        }
    }

    private static string? OptionalString(JsonElement value, string key) =>
        value.TryGetProperty(key, out JsonElement found) ? found.GetString() : null;

    private sealed record Change(string Id, long Clock, string Box, string? Item, string? Name, string? Place, int Delta, string? Photo, bool Seed);
    private sealed class ItemState(string box, string id)
    {
        public readonly string Box = box;
        public readonly string Id = id;
        public string? Name, Photo;
        public long Quantity;
    }
}
