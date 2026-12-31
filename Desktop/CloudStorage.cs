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
    internal virtual Task UploadDeletion(string name, byte[] payload, CancellationToken stop) =>
        Task.FromException(new NotSupportedException("Это хранилище не поддерживает удаление коробок."));

    protected static ByteArrayContent DeletionFile(string name, byte[] payload)
    {
        if (!Catalog.IsRecord(name) || name.EndsWith('\n') || payload.Length is 0 or > Catalog.RecordLimit)
            throw new InvalidDataException("Некорректная запись об удалении коробки.");
        return new ByteArrayContent(payload) { Headers = { ContentType = new("application/octet-stream") } };
    }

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
        // Keep server-supplied reason phrases out of any diagnostics.
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}", null, response.StatusCode);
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

    protected static async Task<JsonDocument> Json(HttpRequestMessage request, CancellationToken stop, HttpClient? transport = null)
    {
        using HttpResponseMessage response = await (transport ?? Http).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
        return JsonDocument.Parse(await Read(response, 5 * 1024 * 1024, stop));
    }

    protected static string Encode(string value) => Uri.EscapeDataString(value);
}

internal sealed class DriveCloud(string clientId, string clientSecret, string refreshToken, HttpClient? transport = null) : CloudStorage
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

    private static async Task<JsonDocument> Token(Dictionary<string, string> form, CancellationToken stop, HttpClient? transport = null)
    {
        using var request = Request(HttpMethod.Post, TokenApi);
        request.Content = new FormUrlEncodedContent(form);
        return await Json(request, stop, transport);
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
            }, stop, transport);
            SetAccess(response.RootElement);
        }
        return "Bearer " + _access;
    }

    private async Task<JsonDocument> Get(string path, CancellationToken stop)
    {
        using var request = Request(HttpMethod.Get, new Uri(Api + path), await Authorization(stop));
        return await Json(request, stop, transport);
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
        using var response = await (transport ?? Http).SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
        return await Read(response, Catalog.RecordLimit, stop);
    }

    internal override async Task UploadDeletion(string name, byte[] payload, CancellationToken stop)
    {
        stop.ThrowIfCancellationRequested();
        using var file = DeletionFile(name, payload);
        var url = new Uri("https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart");
        using var request = Request(HttpMethod.Post, url, await Authorization(stop));
        string metadata = JsonSerializer.Serialize(new { name, parents = new[] { "appDataFolder" } });
        request.Content = new MultipartContent("related")
        {
            new StringContent(metadata, Encoding.UTF8, "application/json"),
            file
        };
        try
        {
            using var response = await Json(request, stop, transport);
            var result = response.RootElement;
            if (result.ValueKind == JsonValueKind.Object && result.TryGetProperty("id", out var id)
                && id.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(id.GetString())
                && (!result.TryGetProperty("name", out var savedName)
                    || savedName.ValueKind == JsonValueKind.String && savedName.ValueEquals(name))) return;
        }
        catch (JsonException) { /* A successful HTTP status alone does not confirm the write. */ }
        throw new InvalidDataException("Google Диск не подтвердил запись. Обновите каталог и проверьте коробку.");
    }
}

internal sealed class PortalCloud(string portal, string folder, string authorization, HttpClient? transport = null) : CloudStorage
{
    internal const string DefaultFolder = "Коробки";
    // Redirects are followed explicitly. The portal key never travels in cookies or follows a redirect.
    private static readonly HttpClient PortalHttp = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        { Timeout = TimeSpan.FromSeconds(30) };
    private readonly Uri _host = ParsePortal(portal);
    private FilesApi Start() => new(_host, authorization, transport ?? PortalHttp);
    private readonly string _folder = Id(folder);

    private static Uri ParsePortal(string address)
    {
        const string prefix = "https://";
        address = address.Trim();
        if (!address.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            || !Uri.TryCreate(address, UriKind.Absolute, out var portal) || !portal.IsWellFormedOriginalString()
            || address.Contains('\\') || address.TrimEnd('/').AsSpan(prefix.Length).Contains('/')
            || portal.Port == 0 || portal.AbsolutePath != "/" || portal.Query.Length != 0 || portal.Fragment.Length != 0 || portal.UserInfo.Length != 0)
            throw new PortalIssue(PortalStep.Input, "Проверьте адрес портала",
                "Введите HTTPS-адрес без пути к папке, параметров и данных пользователя.", PortalField.Portal);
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
            throw new PortalIssue(PortalStep.Input, "Проверьте API-ключ",
                "Вставьте ключ DocSpace целиком, без пробелов и переносов строк.", PortalField.Key);
        return "Bearer " + key;
    }

    // Compare by eye on two devices. Never persist this label or include it in reports.
    internal static string? KeyMark(string? input)
    {
        if (input == null) return null;
        string header;
        try { header = Authorization(input); }
        catch (PortalIssue) { return null; }
        byte[] source = Encoding.UTF8.GetBytes("BoxInventory/DocSpace/v1\n" + header);
        try { return Convert.ToHexString(SHA256.HashData(source).AsSpan(0, 5)).Insert(5, " "); }
        finally { CryptographicOperations.ZeroMemory(source); }
    }

    private static string[] FolderParts(string path)
    {
        static PortalIssue Invalid(string hint) =>
            new(PortalStep.Input, "Проверьте путь к папке", hint, PortalField.Folder);
        path = path.Trim();
        if (path.Length > 512)
            throw Invalid("Путь к папке должен быть одной строкой до 512 символов.");
        if (string.IsNullOrWhiteSpace(path)) path = DefaultFolder;
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.TrimEntries);
        if (parts.Length > 16) throw Invalid("Допустимо не более 16 уровней в пути.");
        for (int i = 0; i < parts.Length; ++i)
        {
            try { parts[i] = parts[i].Normalize(); }
            catch (ArgumentException) { throw Invalid("Удалите недопустимые символы из названия папки."); }
            string part = parts[i];
            if (part is "" or "." or ".." || part.Length > 165 || part.Any(char.IsControl) || part.Any(":*?\"<>|".Contains))
                throw Invalid("Разделяйте названия через / и используйте до 165 символов в названии. Уберите пустые уровни и спецсимволы.");
        }
        return parts;
    }

    internal static async Task<CloudLogin> Connect(string address, string apiKey, string path, CancellationToken stop,
        HttpClient? transport = null, Action<PortalStep>? progress = null, PortalTrace? trace = null) =>
        (await Resolve(address, apiKey, path, true, stop, transport, progress, trace))!;

    // A missing child can only be created on explicit connection. A check never writes or saves a login.
    internal static Task<CloudLogin?> Check(string address, string apiKey, string path, CancellationToken stop,
        HttpClient? transport = null, Action<PortalStep>? progress = null, PortalTrace? trace = null) =>
        Resolve(address, apiKey, path, false, stop, transport, progress, trace);

    private static async Task<CloudLogin?> Resolve(string address, string apiKey, string path, bool create,
        CancellationToken stop, HttpClient? transport, Action<PortalStep>? progress, PortalTrace? trace)
    {
        stop.ThrowIfCancellationRequested();
        if (trace != null)
        {
            trace.Begin(null);
            trace.LastSuccess = null;
        }
        progress?.Invoke(PortalStep.Input);
        var host = ParsePortal(address);
        var auth = Authorization(apiKey);
        var parts = FolderParts(path);
        var api = new FilesApi(host, auth, transport ?? PortalHttp, progress, trace);
        bool byId = parts[0].All(char.IsAsciiDigit);
        if (byId && (!int.TryParse(parts[0], out int id) || id < 1 || id.ToString() != parts[0]))
            throw new PortalIssue(PortalStep.Input, "Проверьте ID папки",
                "Укажите положительный числовой ID без начальных нулей.", PortalField.Folder);
        string folder = byId ? parts[0] : await api.MyDocuments(stop);
        for (int i = byId ? 1 : 0; i < parts.Length; ++i)
        {
            var next = await api.OpenChild(folder, parts[i], create, stop);
            if (next == null) return null;
            folder = next;
        }

        // Validate read access before replacing a working connection, including direct IDs.
        await api.Send(PortalStep.Folder, $"{folder}?count=1&withSubFolders=false", stop, data =>
        {
            if (Id(data.GetProperty("current").GetProperty("id").ToString()) != folder)
                throw new PortalIssue(PortalStep.Folder, "DocSpace вернул другую папку",
                    "Проверьте ID папки в DocSpace и укажите его вместо пути.", PortalField.Folder);
            return true;
        }, folderId: folder);
        var selected = string.Join("/", parts);
        var label = byId && parts.Length == 1 ? $"ID {folder}" : $"{selected} · ID {folder}";
        return new CloudLogin("docspace", $"{host.Authority} · {label}",
            Catalog.CacheFor("docspace:" + host.AbsoluteUri + ":" + folder), host.AbsoluteUri, folder, auth, FolderPath: selected);
    }

    private sealed class FilesApi(Uri portal, string authorization, HttpClient client,
        Action<PortalStep>? progress = null, PortalTrace? trace = null)
    {
        private readonly PortalTrace _trace = trace ?? new();

        internal async Task<T> Send<T>(PortalStep step, string path, CancellationToken stop,
            Func<JsonElement, T> parse, HttpContent? body = null, string? folderId = null)
        {
            stop.ThrowIfCancellationRequested();
            progress?.Invoke(step);
            _trace.Begin(folderId);
            try
            {
                var url = new Uri(portal, "api/2.0/files/" + path);
                using var request = Request(body == null ? HttpMethod.Get : HttpMethod.Post, url, authorization);
                if (step == PortalStep.Link) BypassCache(request);
                request.Content = body;
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stop);
                await _trace.Observe(response, stop);
                if (!response.IsSuccessStatusCode) throw PortalIssue.Http(step, response.StatusCode, _trace);
                using var json = JsonDocument.Parse(await Read(response, 5 * 1024 * 1024, stop));
                T result = parse(json.RootElement.GetProperty("response"));
                _trace.LastSuccess = step;
                return result;
            }
            catch (Exception error) when (!stop.IsCancellationRequested)
            {
                throw PortalIssue.From(error, step, _trace.Status).With(_trace);
            }
        }

        internal Task<string> MyDocuments(CancellationToken stop) =>
            Send(PortalStep.Documents, "@my?count=1", stop, data => Id(data.GetProperty("current").GetProperty("id").ToString()));

        private Task<string?> Find(string parent, string title, CancellationToken stop) =>
            Send(PortalStep.Search, $"{parent}/subfolders", stop, data =>
            {
                string? found = null;
                foreach (var child in data.EnumerateArray())
                {
                    var name = child.GetProperty("title").GetString();
                    if (!title.Equals(name?.Normalize(), StringComparison.OrdinalIgnoreCase)) continue;
                    if (found != null)
                        throw new PortalIssue(PortalStep.Search, "Найдено несколько одноимённых папок",
                            "Введите числовой ID нужной папки вместо пути.", PortalField.Folder);
                    found = Id(child.GetProperty("id").ToString());
                }
                return found;
            }, folderId: parent);

        internal async Task<string?> OpenChild(string parent, string title, bool create, CancellationToken stop)
        {
            string? existing = await Find(parent, title, stop);
            if (existing != null || !create) return existing;
            string created;
            try
            {
                using var body = new StringContent(JsonSerializer.Serialize(new { title }), Encoding.UTF8, "application/json");
                created = await Send(PortalStep.Create, "folder/" + parent, stop, data => Id(data.GetProperty("id").ToString()), body, parent);
            }
            catch (PortalIssue e) when (e.Status is HttpStatusCode.BadRequest or HttpStatusCode.Conflict)
            {
                if (await Find(parent, title, stop) is { } concurrent) return concurrent;
                throw;
            }
            // DocSpace permits identical names. Never silently choose between two concurrent creations.
            if (await Find(parent, title, stop) != created)
                throw new PortalIssue(PortalStep.Create, "Не удалось подтвердить новую папку",
                    "Проверьте её в DocSpace и укажите ID.", PortalField.Folder).With(_trace);
            return created;
        }

        private static void BypassCache(HttpRequestMessage request)
        {
            request.Headers.CacheControl = new() { NoCache = true, NoStore = true };
        }

        private bool SameOrigin(Uri target) => target.Scheme == Uri.UriSchemeHttps && target.Port == portal.Port
            && target.Host.Equals(portal.Host, StringComparison.OrdinalIgnoreCase);

        // Check the original spelling too. Uri alone normalizes encoded path characters and dot segments.
        private bool IsPortalHandler(string raw, Uri target, string id)
        {
            if (!SameOrigin(target) || target.UserInfo.Length != 0 || raw.Contains('#') || raw.Contains('\\')
                || raw.Any(c => char.IsControl(c) || char.IsWhiteSpace(c)) || !target.IsWellFormedOriginalString()) return false;
            int query = raw.IndexOf('?');
            if (query < 0) return false;
            string path = raw[..query];
            const string https = "https://";
            if (path.StartsWith(https, StringComparison.OrdinalIgnoreCase))
            {
                int slash = path.IndexOf('/', https.Length);
                if (slash < 0) return false;
                string authority = path[https.Length..slash];
                if (!authority.Equals(portal.Authority, StringComparison.OrdinalIgnoreCase)
                    && !(portal.IsDefaultPort && authority.Equals(portal.Host + ":443", StringComparison.OrdinalIgnoreCase))) return false;
                path = path[slash..];
            }
            if (path is not ("/filehandler.ashx" or "/Products/Files/HttpHandlers/filehandler.ashx")
                || target.AbsolutePath != path) return false;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string field in raw[(query + 1)..].Split('&'))
            {
                int separator = field.IndexOf('=');
                if (separator <= 0 || separator == field.Length - 1) return false;
                string name = field[..separator], value = field[(separator + 1)..];
                if (!seen.Add(name)) return false;
                bool allowed = name switch
                {
                    "action" => value is "stream" or "download",
                    "fileid" => value == id,
                    "version" => value.All(char.IsAsciiDigit),
                    "stream_auth" or "authkey" => !value.Contains(';') && !value.Contains('?'),
                    _ => false
                };
                if (!allowed) return false;
            }
            return seen.Contains("action") && seen.Contains("fileid");
        }

        internal async Task<byte[]> Download(string folderId, string id, CancellationToken stop)
        {
            _trace.FileId = int.Parse(Id(id));
            try
            {
                return await DownloadOnce(folderId, id, stop);
            }
            catch (PortalIssue error) when (error.Step == PortalStep.Download &&
                _trace.CanRenew && !stop.IsCancellationRequested)
            {
                // Retry a rejected temporary URL once. Never replay a failed authenticated API call.
                _trace.PreviousStatus = error.Status;
                _trace.LastSuccess = null;
                return await DownloadOnce(folderId, id, stop);
            }
        }

        private async Task<byte[]> DownloadOnce(string folderId, string id, CancellationToken stop)
        {
            var link = await Send(PortalStep.Link, $"file/{id}/presigneduri", stop, data =>
            {
                string? raw = data.GetString();
                if (string.IsNullOrWhiteSpace(raw)) throw new InvalidDataException();
                var target = new Uri(portal, raw);
                return (Url: target, PortalHandler: IsPortalHandler(raw, target, id));
            }, folderId: folderId);
            Uri signed = link.Url;
            try
            {
                for (int attempt = 0; attempt < 5; attempt++)
                {
                    stop.ThrowIfCancellationRequested();
                    _trace.Begin(folderId);
                    _trace.External = !SameOrigin(signed);
                    _trace.Redirects = attempt;
                    _trace.WithPortalKey = attempt == 0 && link.PortalHandler;
                    using var download = Request(HttpMethod.Get, signed, _trace.WithPortalKey ? authorization : null);
                    BypassCache(download);
                    using var data = await client.SendAsync(download, HttpCompletionOption.ResponseHeadersRead, stop);
                    await _trace.Observe(data, stop);
                    stop.ThrowIfCancellationRequested();
                    if ((int)data.StatusCode is 301 or 302 or 303 or 307 or 308 && data.Headers.Location is { } location)
                    {
                        signed = new Uri(signed, location);
                        continue;
                    }
                    if (!data.IsSuccessStatusCode) throw PortalIssue.Http(PortalStep.Download, data.StatusCode, _trace);
                    if (_trace.Format == "HTML") throw new InvalidDataException();
                    return await Read(data, Catalog.RecordLimit, stop);
                }
                throw new InvalidDataException();
            }
            catch (Exception error) when (!stop.IsCancellationRequested)
            {
                throw PortalIssue.From(error, PortalStep.Download, _trace.Status).With(_trace);
            }
        }
    }

    internal override async Task<Dictionary<string, string>> List(CancellationToken stop)
    {
        var result = new Dictionary<string, string>();
        int offset = 0;
        var api = Start();
        while (true)
        {
            int advance = await api.Send(PortalStep.List, $"{_folder}?count=100&withSubFolders=false&startIndex={offset}", stop, contents =>
            {
                if (Id(contents.GetProperty("current").GetProperty("id").ToString()) != _folder)
                    throw new PortalIssue(PortalStep.List, "DocSpace вернул другую папку",
                        "Проверьте ID папки в настройках подключения.", PortalField.Folder);
                JsonElement files = contents.GetProperty("files");
                foreach (JsonElement file in files.EnumerateArray())
                {
                    string name = file.GetProperty("title").GetString()!;
                    if (Catalog.IsRecord(name)) result.TryAdd(name, Id(file.GetProperty("id").ToString()));
                }
                int count = files.GetArrayLength() + contents.GetProperty("folders").GetArrayLength();
                return offset + count >= contents.GetProperty("total").GetInt32() ? 0 : count;
            }, folderId: _folder);
            if (advance == 0) return result;
            offset += advance;
        }
    }

    internal override Task<byte[]> Download(string id, CancellationToken stop) => Start().Download(_folder, id, stop);

    internal override async Task UploadDeletion(string name, byte[] payload, CancellationToken stop)
    {
        using var body = new MultipartFormDataContent { { DeletionFile(name, payload), "File", name } };
        await Start().Send(PortalStep.Upload, $"{_folder}/upload", stop, data =>
        {
            var file = data[0];
            if (file.TryGetProperty("title", out var title) && !title.ValueEquals(name)) throw new InvalidDataException();
            return Id(file.GetProperty("id").ToString());
        }, body, _folder);
    }
}
