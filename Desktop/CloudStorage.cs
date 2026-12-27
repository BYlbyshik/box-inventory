using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace BoxInventory.Windows;

internal sealed record CloudLogin(string Mode, string Account, string Cache, string? Portal = null,
    string? Folder = null, string? Token = null, string? ClientId = null, string? ClientSecret = null)
{
    private static readonly string FilePath = Path.Combine(Catalog.AppData, "connection.dat");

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

internal sealed class PortalCloud(string portal, string folder, string authorization) : CloudStorage
{
    private readonly Uri _portal = ParsePortal(portal);

    internal static Uri ParsePortal(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var portal) || portal.Scheme != "https"
            || portal.AbsolutePath != "/" || portal.Query.Length != 0 || portal.Fragment.Length != 0 || portal.UserInfo.Length != 0)
            throw new ArgumentException("Введите HTTPS-адрес портала.");
        return portal;
    }

    internal static string Id(string value)
    {
        if (!int.TryParse(value, out int id) || id < 1 || id.ToString() != value) throw new ArgumentException("Укажите числовой ID папки или файла.");
        return value;
    }

    internal static async Task<string> SignIn(string portal, string login, string password, string code, CancellationToken stop)
    {
        string path = "api/2.0/authentication" + (code.Length == 0 ? "" : "/" + Encode(code));
        using var request = Request(HttpMethod.Post, new Uri(ParsePortal(portal), path));
        request.Content = new StringContent(JsonSerializer.Serialize(new { userName = login, password, code }), Encoding.UTF8, "application/json");
        using var response = await Json(request, stop);
        JsonElement result = response.RootElement.GetProperty("response");
        if (!result.TryGetProperty("token", out var token) || string.IsNullOrEmpty(token.GetString()))
            throw new InvalidOperationException("Подтвердите вход в DocSpace или используйте токен доступа.");
        return token.GetString()!;
    }

    internal override async Task<Dictionary<string, string>> List(CancellationToken stop)
    {
        var result = new Dictionary<string, string>();
        int offset = 0;
        while (true)
        {
            Uri page = new(_portal, $"api/2.0/files/{Id(folder)}?count=100&withSubFolders=false&startIndex={offset}");
            using var request = Request(HttpMethod.Get, page, authorization);
            using var response = await Json(request, stop);
            var contents = response.RootElement.GetProperty("response");
            JsonElement files = contents.GetProperty("files");
            foreach (JsonElement file in files.EnumerateArray())
            {
                string name = file.GetProperty("title").GetString()!;
                JsonElement fileId = file.GetProperty("id");
                if (Catalog.IsRecord(name)) result.TryAdd(name, fileId.ToString());
            }
            int count = files.GetArrayLength() + contents.GetProperty("folders").GetArrayLength();
            if (count == 0 || offset + count >= contents.GetProperty("total").GetInt32()) return result;
            offset += count;
        }
    }

    internal override async Task<byte[]> Download(string id, CancellationToken stop)
    {
        using var lookup = Request(HttpMethod.Get, new Uri(_portal, $"api/2.0/files/file/{Id(id)}/presigneduri"), authorization);
        using var response = await Json(lookup, stop);
        Uri signed = new(_portal, response.RootElement.GetProperty("response").GetString()!);
        for (int attempt = 0; attempt < 5; attempt++)
        {
            using var download = Request(HttpMethod.Get, signed);
            using var data = await Http.SendAsync(download, HttpCompletionOption.ResponseHeadersRead, stop);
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
