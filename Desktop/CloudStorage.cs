using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BoxInventory.Windows;

internal sealed record CloudLogin(string Mode, string Account, string Cache, string? Portal = null,
    string? Folder = null, string? Token = null, string? ClientId = null, string? ClientSecret = null,
    string? FolderPath = null)
{
    private static readonly string FilePath = Path.Combine(Catalog.AppData, "connection.dat");

    public override string ToString() => $"{Mode} · {Account}";

    internal static CloudLogin? Load()
    {
        if (!File.Exists(FilePath)) return null;
        byte[] content = ProtectedData.Unprotect(File.ReadAllBytes(FilePath), null, DataProtectionScope.CurrentUser);
        return JsonSerializer.Deserialize<CloudLogin>(content);
    }

    internal void Save()
    {
        Directory.CreateDirectory(Catalog.AppData);
        byte[] data = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(this), null, DataProtectionScope.CurrentUser);
        string temporary = FilePath + ".tmp";
        File.WriteAllBytes(temporary, data);
        File.Move(temporary, FilePath, true);
    }

    internal static void Clear() => File.Delete(FilePath);
}

internal abstract class CloudStorage
{
    protected static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(30) };

    internal abstract Task<Dictionary<string, string>> List(CancellationToken stop);
    internal abstract Task<byte[]> Download(string id, CancellationToken stop);

    internal static CloudStorage From(CloudLogin login) => login.Mode == "google"
        ? new DriveCloud(login.ClientId!, login.ClientSecret!, login.Token!)
        : new PortalCloud(login.Portal!, login.Folder!, login.Token!);

    protected static HttpRequestMessage Request(HttpMethod method, Uri address, string? authorization = null)
    {
        if (address.Scheme != "https" || address.UserInfo.Length != 0)
            throw new InvalidDataException("Требуется HTTPS-адрес хранилища.");
        var request = new HttpRequestMessage(method, address);
        if (authorization != null) request.Headers.TryAddWithoutValidation("Authorization", authorization);
        return request;
    }

    protected static async Task<byte[]> Read(HttpResponseMessage response, int limit, CancellationToken stop)
    {
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > limit) throw new InvalidDataException("Превышен размер файла.");
        using Stream input = await response.Content.ReadAsStreamAsync(stop);
        using var buffer = new MemoryStream();
        byte[] chunk = new byte[32768];
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stop);
        deadline.CancelAfter(TimeSpan.FromSeconds(35));
        int count;
        while ((count = await input.ReadAsync(chunk, deadline.Token)) != 0)
        {
            if (buffer.Length + count > limit) throw new InvalidDataException("Превышен размер файла.");
            buffer.Write(chunk, 0, count);
        }
        return buffer.ToArray();
    }

    protected static async Task<JsonDocument> Json(HttpRequestMessage request, CancellationToken stop)
    {
        using HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
        return JsonDocument.Parse(await Read(response, 5 * 1024 * 1024, stop));
    }

    protected static string Encode(string value) => Uri.EscapeDataString(value);
}

internal sealed class DriveCloud(string clientId, string clientSecret, string refreshToken) : CloudStorage
{
    internal const string Scope = "https://www.googleapis.com/auth/drive.appdata";
    private const string Api = "https://www.googleapis.com/drive/v3/";
    private static readonly Uri TokenApi = new("https://oauth2.googleapis.com/token");
    private string? _access;
    private DateTimeOffset _expires;

    internal static async Task<CloudLogin> SignIn(string credentialsPath, CancellationToken stop)
    {
        using JsonDocument data = JsonDocument.Parse(await File.ReadAllTextAsync(credentialsPath, stop));
        if (!data.RootElement.TryGetProperty("installed", out JsonElement client))
            throw new InvalidDataException("Выберите OAuth JSON для клиента Desktop app.");
        string id = client.GetProperty("client_id").GetString()!;
        string secret = client.GetProperty("client_secret").GetString()!;
        string state = UrlSafe(RandomNumberGenerator.GetBytes(32));
        string verifier = UrlSafe(RandomNumberGenerator.GetBytes(32));
        string challenge = UrlSafe(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        string redirect = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/oauth2/";
        try
        {
            string url = "https://accounts.google.com/o/oauth2/v2/auth?response_type=code&access_type=offline"
                + "&prompt=" + Encode("consent select_account") + "&scope=" + Encode(Scope)
                + "&client_id=" + Encode(id) + "&redirect_uri=" + Encode(redirect)
                + "&state=" + Encode(state) + "&code_challenge_method=S256&code_challenge=" + Encode(challenge);
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            timeout.CancelAfter(TimeSpan.FromMinutes(3));
            string code = await Receive(listener, state, timeout.Token);
            using var response = await Token(new()
            {
                ["client_id"] = id, ["client_secret"] = secret, ["grant_type"] = "authorization_code",
                ["code"] = code, ["redirect_uri"] = redirect, ["code_verifier"] = verifier
            }, stop);
            var result = response.RootElement;
            string refresh = result.GetProperty("refresh_token").GetString()!;
            var drive = new DriveCloud(id, secret, refresh);
            drive.SetAccess(result);
            using var account = await drive.Get("about?fields=user(emailAddress,permissionId)", stop);
            JsonElement user = account.RootElement.GetProperty("user");
            string email = user.GetProperty("emailAddress").GetString()!;
            string subject = user.GetProperty("permissionId").GetString()!;
            return new CloudLogin("google", email, Catalog.CacheFor("drive:" + id + ":" + subject),
                Token: refresh, ClientId: id, ClientSecret: secret);
        }
        finally { listener.Stop(); }
    }

    private static async Task<string> Receive(TcpListener listener, string state, CancellationToken stop)
    {
        while (true)
        {
            using TcpClient peer = await listener.AcceptTcpClientAsync(stop);
            using NetworkStream stream = peer.GetStream();
            using var header = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);
            using var requestTimeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
            requestTimeout.CancelAfter(TimeSpan.FromSeconds(4));
            string? request = await header.ReadLineAsync(requestTimeout.Token);
            if (request is not { Length: > 4 and < 8192 }) continue;
            string[] parts = request.Split(' ');
            if (parts.Length != 3 || parts[0] != "GET" || !parts[1].StartsWith("/oauth2/?", StringComparison.Ordinal))
                continue;
            var callback = new Uri("http://127.0.0.1" + parts[1]);
            var values = new Dictionary<string, string>();
            foreach (string field in callback.Query.TrimStart('?').Split('&'))
            {
                int equals = field.IndexOf('=');
                if (equals > 0) values.TryAdd(WebUtility.UrlDecode(field[..equals]), WebUtility.UrlDecode(field[(equals + 1)..]));
            }
            if (!values.TryGetValue("state", out var returnedState) || returnedState != state) continue;
            bool accepted = values.TryGetValue("code", out var code) && !string.IsNullOrEmpty(code);
            string message = accepted ? "Вернитесь в приложение «Коробки»." : "Вход в Google отменён.";
            byte[] body = Encoding.UTF8.GetBytes(message);
            byte[] response = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
            await stream.WriteAsync(response, stop);
            await stream.WriteAsync(body, stop);
            if (accepted) return code!;
            throw new InvalidOperationException("Вход в Google отменён.");
        }
    }

    private static string UrlSafe(byte[] data) =>
        Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static async Task<JsonDocument> Token(Dictionary<string, string> form, CancellationToken stop)
    {
        using var request = Request(HttpMethod.Post, TokenApi);
        request.Content = new FormUrlEncodedContent(form);
        return await Json(request, stop);
    }

    private void SetAccess(JsonElement token)
    {
        _access = token.GetProperty("access_token").GetString()!;
        _expires = DateTimeOffset.UtcNow.AddSeconds(token.GetProperty("expires_in").GetInt32() - 60);
    }

    private async Task<string> Authorization(CancellationToken stop)
    {
        if (_access == null || _expires < DateTimeOffset.UtcNow)
        {
            using var response = await Token(new()
            {
                ["client_id"] = clientId, ["client_secret"] = clientSecret, ["grant_type"] = "refresh_token",
                ["refresh_token"] = refreshToken
            }, stop);
            SetAccess(response.RootElement);
        }
        return "Bearer " + _access;
    }

    private async Task<JsonDocument> Get(string path, CancellationToken stop)
    {
        using var request = Request(HttpMethod.Get, new Uri(Api + path), await Authorization(stop));
        return await Json(request, stop);
    }

    internal override async Task<Dictionary<string, string>> List(CancellationToken stop)
    {
        var result = new Dictionary<string, string>();
        string? page = null;
        do
        {
            var query = "files?spaces=appDataFolder&pageSize=1000&fields=nextPageToken,files(id,name)"
                + "&q=" + Encode("name contains 'boxinv-sync-v1-'");
            if (page != null) query += "&pageToken=" + Encode(page);
            using var response = await Get(query, stop);
            foreach (JsonElement file in response.RootElement.GetProperty("files").EnumerateArray())
            {
                string name = file.GetProperty("name").GetString()!;
                if (Catalog.IsRecord(name)) result.TryAdd(name, file.GetProperty("id").GetString()!);
            }
            page = response.RootElement.TryGetProperty("nextPageToken", out var next) ? next.GetString() : null;
        } while (!string.IsNullOrEmpty(page));
        return result;
    }

    internal override async Task<byte[]> Download(string id, CancellationToken stop)
    {
        using var request = Request(HttpMethod.Get, new Uri(Api + "files/" + Encode(id) + "?alt=media"), await Authorization(stop));
        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
        return await Read(response, Catalog.RecordLimit, stop);
    }
}

internal sealed class PortalCloud(string portal, string folder, string authorization, HttpClient? transport = null) : CloudStorage
{
    internal const string DefaultFolder = "Коробки";
    private readonly FilesApi _files = new(ParsePortal(portal), authorization, transport ?? Http);
    private readonly string _folder = Id(folder);

    private static Uri ParsePortal(string address)
    {
        const string prefix = "https://";
        address = address.Trim();
        if (!address.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(address, UriKind.Absolute, out var portal) || !portal.IsWellFormedOriginalString()
            || address.Contains('\\') || address.TrimEnd('/').AsSpan(prefix.Length).Contains('/')
            || portal.AbsolutePath != "/" || portal.Query.Length != 0 || portal.Fragment.Length != 0 || portal.UserInfo.Length != 0)
            throw new ArgumentException("Введите HTTPS-адрес портала без пути и параметров.");
        return portal;
    }

    private static string Id(string value)
    {
        if (!int.TryParse(value, out int id) || id < 1 || id.ToString() != value)
            throw new InvalidDataException("Проверьте числовой ID папки или файла DocSpace.");
        return value;
    }

    private static string Authorization(string key)
    {
        key = key.Trim();
        if (key.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) key = key[7..].Trim();
        if (key.Length == 0 || key.Equals("Bearer", StringComparison.OrdinalIgnoreCase)
            || key.Any(ch => ch < '!' || ch > '~'))
            throw new ArgumentException("Вставьте API-ключ DocSpace целиком, без пробелов.");
        return "Bearer " + key;
    }

    private static string[] FolderParts(string path)
    {
        path = path.Trim();
        if (path.Length > 512)
            throw new ArgumentException("Путь к папке должен быть одной строкой до 512 символов.");
        if (string.IsNullOrWhiteSpace(path)) path = DefaultFolder;
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length > 16) throw new ArgumentException("Допустимо не более 16 уровней в пути.");
        for (int i = 0; i < parts.Length; ++i)
        {
            string part = parts[i] = parts[i].Normalize();
            if (part is "" or "." or ".." || part.Length > 165 || part.Any(char.IsControl) || part.Any(":*?\"<>|".Contains))
                throw new ArgumentException("Проверьте названия папок. Разделяйте их через / и используйте до 165 символов в названии.");
        }
        return parts;
    }

    internal static async Task<CloudLogin> Connect(string address, string apiKey, string path, CancellationToken stop,
        HttpClient? transport = null)
    {
        var host = ParsePortal(address);
        var auth = Authorization(apiKey);
        var parts = FolderParts(path);
        var api = new FilesApi(host, auth, transport ?? Http);
        bool byId = parts[0].All(char.IsAsciiDigit);
        string folder = byId ? Id(parts[0]) : await api.MyDocuments(stop);
        for (int i = byId ? 1 : 0; i < parts.Length; ++i)
            folder = await api.OpenChild(folder, parts[i], stop);

        // Validate read access before replacing a working connection, including direct IDs.
        using var check = await api.Send($"{folder}?count=1&withSubFolders=false", stop);
        var content = check.RootElement.GetProperty("response");
        if (Id(content.GetProperty("current").GetProperty("id").ToString()) != folder)
            throw new InvalidDataException("DocSpace вернул другую папку. Проверьте её ID.");
        var selected = string.Join("/", parts);
        var label = byId && parts.Length == 1 ? $"ID {folder}" : $"{selected} · ID {folder}";
        return new CloudLogin("docspace", $"{host.Authority} · {label}",
            Catalog.CacheFor("docspace:" + host.AbsoluteUri + ":" + folder), host.AbsoluteUri, folder, auth, FolderPath: selected);
    }

    private sealed class FilesApi(Uri portal, string authorization, HttpClient client)
    {
        internal async Task<JsonDocument> Send(string path, CancellationToken stop, string? newTitle = null)
        {
            var url = new Uri(portal, "api/2.0/files/" + path);
            using var request = Request(newTitle == null ? HttpMethod.Get : HttpMethod.Post, url, authorization);
            if (newTitle != null)
                request.Content = new StringContent(JsonSerializer.Serialize(new { title = newTitle }), Encoding.UTF8, "application/json");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
            switch (response.StatusCode)
            {
                case HttpStatusCode.Unauthorized:
                    throw new InvalidDataException("DocSpace не принял API-ключ. Проверьте ключ и срок действия.");
                case HttpStatusCode.Forbidden:
                    throw new InvalidDataException(newTitle == null
                        ? "Нет доступа к папке. Проверьте права ключа на чтение файлов и папок DocSpace."
                        : "Нет прав для создания папки. Создайте её на телефоне или разрешите ключу запись.");
                case HttpStatusCode.NotFound:
                    throw new InvalidDataException("Папка DocSpace не найдена. Проверьте адрес портала и ID папки.");
            }
            return JsonDocument.Parse(await Read(response, 5 * 1024 * 1024, stop));
        }

        internal async Task<string> MyDocuments(CancellationToken stop)
        {
            using var root = await Send("@my?count=1", stop);
            return Id(root.RootElement.GetProperty("response").GetProperty("current").GetProperty("id").ToString());
        }

        private async Task<string?> Find(string parent, string title, CancellationToken stop)
        {
            using var children = await Send($"{parent}/subfolders", stop);
            string? found = null;
            foreach (var child in children.RootElement.GetProperty("response").EnumerateArray())
            {
                var name = child.GetProperty("title").GetString();
                if (!title.Equals(name?.Normalize(), StringComparison.OrdinalIgnoreCase)) continue;
                if (found != null)
                    throw new InvalidDataException("Найдено несколько папок с таким названием. Введите числовой ID нужной папки.");
                found = Id(child.GetProperty("id").ToString());
            }
            return found;
        }

        internal async Task<string> OpenChild(string parent, string title, CancellationToken stop)
        {
            if (await Find(parent, title, stop) is { } existing) return existing;
            string created;
            try
            {
                using var result = await Send("folder/" + parent, stop, title);
                created = Id(result.RootElement.GetProperty("response").GetProperty("id").ToString());
            }
            catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
            {
                if (await Find(parent, title, stop) is { } concurrent) return concurrent;
                throw;
            }
            // DocSpace permits identical names. Never silently choose between two concurrent creations.
            if (await Find(parent, title, stop) != created)
                throw new InvalidDataException("Не удалось подтвердить новую папку. Проверьте её в DocSpace и укажите ID.");
            return created;
        }

        internal async Task<byte[]> Download(string id, CancellationToken stop)
        {
            using var response = await Send($"file/{Id(id)}/presigneduri", stop);
            Uri signed = new(portal, response.RootElement.GetProperty("response").GetString()!);
            for (int attempt = 0; attempt < 5; attempt++)
            {
                using var download = Request(HttpMethod.Get, signed);
                using var data = await client.SendAsync(download, HttpCompletionOption.ResponseHeadersRead, stop);
                int status = (int)data.StatusCode;
                if (status is 301 or 302 or 303 or 307 or 308 && data.Headers.Location is { } location)
                {
                    signed = new Uri(signed, location);
                    continue;
                }
                return await Read(data, Catalog.RecordLimit, stop);
            }
            throw new IOException("Не удалось получить файл DocSpace.");
        }
    }

    internal override async Task<Dictionary<string, string>> List(CancellationToken stop)
    {
        var result = new Dictionary<string, string>();
        int offset = 0;
        while (true)
        {
            using var response = await _files.Send($"{_folder}?count=100&withSubFolders=false&startIndex={offset}", stop);
            var contents = response.RootElement.GetProperty("response");
            JsonElement files = contents.GetProperty("files");
            foreach (JsonElement file in files.EnumerateArray())
            {
                string name = file.GetProperty("title").GetString()!;
                if (Catalog.IsRecord(name)) result.TryAdd(name, Id(file.GetProperty("id").ToString()));
            }
            int count = files.GetArrayLength() + contents.GetProperty("folders").GetArrayLength();
            if (count == 0 || offset + count >= contents.GetProperty("total").GetInt32()) return result;
            offset += count;
        }
    }

    internal override Task<byte[]> Download(string id, CancellationToken stop) => _files.Download(id, stop);
}
