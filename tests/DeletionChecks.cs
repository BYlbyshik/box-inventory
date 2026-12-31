using System.Net;
using System.Text.Json;
using BoxInventory.Windows;

internal static class DeletionChecks
{
    internal static async Task Run(string root, byte[] photo)
    {
        await LocalAndMesh(root, photo);
        InvalidRecords(Path.Combine(root, "delete-invalid"));
        await Cloud(root);
        Console.WriteLine("OK  Box deletion, stale confirmations, reordered and duplicate delivery, offline edits and restart");
        Console.WriteLine("OK  Malformed deletions, cloud refresh, denied writes and confirmed replication");
    }

    private static async Task LocalAndMesh(string root, byte[] photo)
    {
        string path = Path.Combine(root, "delete-source");
        var source = new Catalog(path);
        var offline = new Catalog(Path.Combine(root, "delete-offline"));
        var fresh = new Catalog(Path.Combine(root, "delete-fresh"));
        string id = source.SaveBox(null, "Камеры", "Полка 1");
        source.SaveItem(id, null, "Плёнка", 2, false, photo);
        var pending = source.Read().Single();
        source.SaveItem(id, pending.Items.Single(), "Плёнка", 3, false, null);
        var current = source.Read().Single();
        var before = source.Ids();
        await Reject<InvalidOperationException>(source.DeleteBoxAsync(pending, null, default));
        await Reject<OperationCanceledException>(source.DeleteBoxAsync(current, null, new CancellationToken(true)));
        Check(source.Ids().Count == before.Count && source.Read().Single().Items.Single().Quantity == 3,
            "Stale or cancelled delete changed the journal");
        foreach (var key in before) offline.AcceptRecord(key, source.ReadRecord(key));

        await source.DeleteBoxAsync(current, null, default);
        Check(source.Read().Count == 0 && new Catalog(path).Read().Count == 0, "Deleted box returned on restart");
        string deletion = source.Ids().Except(before).Single();
        byte[] record = source.ReadRecord(deletion);
        using var json = JsonDocument.Parse(record);
        var change = json.RootElement.GetProperty("event");
        Check(change.GetProperty("box").GetString() == id && change.GetProperty("deleted").GetBoolean()
            && change.GetProperty("name").GetString()!.Length > 0 && change.GetProperty("place").GetString() != null,
            "Deletion must identify the target and remain readable by older v1 clients");

        // The second offline edit has a later logical clock than the deletion.
        offline.SaveItem(id, current.Items.Single(), "Плёнка", 4, false, null);
        offline.SaveBox(offline.Read().Single(), "Проекторы", "Полка 2");
        fresh.AcceptRecord(deletion, record);
        foreach (string key in offline.Ids().Reverse())
        {
            var data = offline.ReadRecord(key);
            fresh.AcceptRecord(key, data);
            source.AcceptRecord(key, data);
            Check(fresh.Read().Count == 0 && source.Read().Count == 0, "Late delivery briefly revived a deleted box");
        }
        var allIds = offline.Ids().Append(deletion).ToHashSet();
        offline.AcceptRecord(deletion, record);
        foreach (var replica in new[] { source, offline, fresh })
        {
            replica.AcceptRecord(deletion, record);
            Check(replica.Read().Count == 0 && allIds.SetEquals(replica.Ids()), "Duplicate deletion or divergent replica");
        }

        string replacement = source.SaveBox(null, current.Name, current.Place);
        string empty = source.SaveBox(null, "Пустая", "");
        await source.DeleteBoxAsync(source.Read().Single(box => box.Id == empty), null, default);
        await Reject<InvalidOperationException>(source.DeleteBoxAsync(current, null, default));
        var remaining = new Catalog(path).Read().Single();
        Check(replacement != id && remaining.Id == replacement && remaining.Name == current.Name && remaining.Items.Count == 0,
            "Same-name replacement inherited the old ID, contents or deletion");
    }

    private static void InvalidRecords(string path)
    {
        var catalog = new Catalog(path);
        string box = catalog.SaveBox(null, "Архив", "");
        foreach (var change in new object[]
        {
            new { box, name = "X", place = "", deleted = false },
            new { box, name = "X", place = "", deleted = "true" },
            new { box, name = "X", place = "", deleted = 1 },
            new { box, name = "X", place = "", deleted = (bool?)null },
            new { box, name = "X", deleted = true },
            new { box, place = "", deleted = true },
            new { box, name = " ", place = "", deleted = true },
            new { box, name = "X", place = "", deleted = true, item = Guid.NewGuid().ToString() },
            new { box, name = "X", place = "", deleted = true, seed = true },
            new { box, name = "X", place = "", deleted = true, delta = -1 },
            new { box = "bad-id", name = "X", place = "", deleted = true }
        })
        {
            string id = Guid.NewGuid().ToString();
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(new { version = 1, id, clock = 2, @event = change });
            try { catalog.AcceptRecord(id, data); }
            catch (InvalidDataException) { continue; }
            throw new Exception($"Accepted malformed deletion: {change}");
        }
        Check(catalog.Ids().Count == 1 && new Catalog(path).Read().Single().Id == box, "Invalid deletion persisted");
    }

    private static async Task Cloud(string root)
    {
        var remote = new Catalog(Path.Combine(root, "delete-remote"));
        var cloud = new TestCloud(remote);
        string path = Path.Combine(root, "delete-client");
        var client = new Catalog(path);
        string id = remote.SaveBox(null, "Инструменты", "Стеллаж");
        remote.SaveItem(id, null, "Молоток", 1, false, null);
        var pending = (await client.Pull(cloud, default)).Single();
        remote.SaveBox(remote.Read().Single(), pending.Name, "Полка 2");
        await Reject<InvalidOperationException>(client.DeleteBoxAsync(pending, cloud, default));
        var current = client.Read().Single();
        Check(current.Place == "Полка 2" && cloud.Attempts == 0, "A remote change did not invalidate confirmation before upload");

        var observer = new Catalog(Path.Combine(root, "delete-observer"));
        var observed = (await observer.Pull(cloud, default)).Single();
        var before = remote.Ids();
        cloud.DenyWrites = true;
        await Reject<HttpRequestException>(client.DeleteBoxAsync(current, cloud, default));
        Check(cloud.Attempts == 1 && remote.Ids().Count == before.Count && client.Ids().Count == before.Count
            && new Catalog(path).Read().Single().Items.Single().Name == "Молоток", "Refused write removed local data");

        cloud.DenyWrites = false;
        var reply = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cloud.Acknowledgment = reply.Task;
        Task deleting = client.DeleteBoxAsync(current, cloud, default);
        Check(!deleting.IsCompleted && client.Read().Single().Id == id && client.Ids().Count == before.Count,
            "Client deleted the box before receiving the server's acknowledgment");
        reply.SetResult();
        await deleting;
        string key = remote.Ids().Except(before).Single();
        Check(client.Read().Count == 0 && remote.Read().Count == 0 && client.ReadRecord(key).SequenceEqual(remote.ReadRecord(key)),
            "Cloud and local deletion records differ");
        await Reject<InvalidOperationException>(observer.DeleteBoxAsync(observed, cloud, default));
        Check(observer.Read().Count == 0 && cloud.Attempts == 2, "Another device re-uploaded an existing deletion");
    }

    private sealed class TestCloud(Catalog remote) : CloudStorage
    {
        internal bool DenyWrites { get; set; }
        internal Task Acknowledgment { get; set; } = Task.CompletedTask;
        internal int Attempts { get; private set; }
        internal override Task<Dictionary<string, string>> List(CancellationToken stop) =>
            Task.FromResult(remote.Ids().ToDictionary(id => $"boxinv-sync-v1-{id}.bin", id => id));
        internal override Task<byte[]> Download(string id, CancellationToken stop) => Task.FromResult(remote.ReadRecord(id));

        internal override Task UploadDeletion(string name, byte[] payload, CancellationToken stop)
        {
            Attempts++;
            using var json = JsonDocument.Parse(payload);
            string id = json.RootElement.GetProperty("id").GetString()!;
            Check(name == $"boxinv-sync-v1-{id}.bin" && !remote.Ids().Contains(id)
                && json.RootElement.GetProperty("event").GetProperty("deleted").GetBoolean(), "Expected one new deletion record");
            if (DenyWrites) return Task.FromException(new HttpRequestException("Forbidden", null, HttpStatusCode.Forbidden));
            remote.AcceptRecord(id, payload);
            return Acknowledgment;
        }
    }

    private static async Task Reject<T>(Task operation) where T : Exception
    {
        try { await operation; }
        catch (T) { return; }
        throw new Exception($"Expected {typeof(T).Name} during deletion");
    }

    private static void Check(bool success, string message)
    {
        if (!success) throw new Exception(message);
    }
}
