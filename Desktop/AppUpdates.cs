using System.Text.Json;

namespace BoxInventory.Windows;

// A release is only offered after validating the exact Windows asset. Never persist or launch a URL from a response.
internal sealed class AppUpdates
{
    private const string Repository = "BYlbyshik/box-inventory";
    private const string Asset = "BoxInventory-Windows.exe";
    internal const string ReleasesUrl = "https://github.com/" + Repository + "/releases";
    private static readonly HttpClient GitHub = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
    {
        Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1024 * 1024
    };
    internal static readonly Version Installed = Version.Parse(typeof(AppUpdates).Assembly.GetName().Version!.ToString(3));
    private sealed record Preferences(bool Automatic = true, DateTimeOffset? Attempt = null,
        DateTimeOffset? Checked = null, string? PendingTag = null);

    private readonly string _path;
    private readonly HttpClient _client;
    private Preferences _prefs;
    internal bool Automatic => _prefs.Automatic;
    internal DateTimeOffset? LastCheck => _prefs.Checked;
    internal Version? Available { get; private set; }
    internal bool Busy { get; private set; }
    internal string? Error { get; private set; }
    internal event Action? Changed;

    internal AppUpdates(string? path = null, HttpClient? client = null)
    {
        _path = path ?? Path.Combine(Catalog.AppData, "updates.json");
        _client = client ?? GitHub;
        try { _prefs = JsonSerializer.Deserialize<Preferences>(File.ReadAllText(_path)) ?? new(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { _prefs = new(); }
        if (ParseTag(_prefs.PendingTag) is { } version && version > Installed) Available = version;
    }

    private static Version? ParseTag(string? tag) =>
        tag is { Length: > 1 } && tag[0] == 'v' && Version.TryParse(tag.AsSpan(1), out var version)
        && version.Build >= 0 && version.Revision < 0 && tag == $"v{version}" ? version : null;

    internal static string DownloadUrl(Version version) =>
        $"{ReleasesUrl}/download/v{version}/{Asset}";

    internal static Version? ReadRelease(JsonElement release, Version current)
    {
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        var version = ParseTag(release.GetProperty("tag_name").GetString()) ?? throw new InvalidDataException();
        if (version <= current) return null;
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() == Asset &&
                asset.GetProperty("state").GetString() == "uploaded" &&
                asset.GetProperty("size").GetInt64() > 0 &&
                asset.GetProperty("browser_download_url").GetString() == DownloadUrl(version))
                return version;
        }
        throw new InvalidDataException();
    }

    internal void SetAutomatic(bool value)
    {
        if (value == Automatic) return;
        _prefs = _prefs with { Automatic = value };
        Save();
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(_prefs));
            File.Move(temporary, _path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    // Only classify a small set of GitHub signals. Never display server strings or response headers.
    private static bool RateMessage(byte[] body)
    {
        if (body.Length > 16384) return false;
        try
        {
            using var json = JsonDocument.Parse(body);
            if (json.RootElement.ValueKind != JsonValueKind.Object
                || !json.RootElement.TryGetProperty("message", out var message)
                || message.ValueKind != JsonValueKind.String) return false;
            string text = message.GetString()!;
            return text.StartsWith("API rate limit exceeded", StringComparison.OrdinalIgnoreCase)
                || text.StartsWith("You have exceeded a secondary rate limit", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException) { return false; }
    }

    private static string? ResponseIssue(HttpResponseMessage response, byte[] body)
    {
        int code = (int)response.StatusCode;
        bool html = string.Equals(response.Content.Headers.ContentType?.MediaType, "text/html", StringComparison.OrdinalIgnoreCase)
            || System.Text.Encoding.UTF8.GetString(body, 0, Math.Min(128, body.Length))
                .TrimStart('\uFEFF', ' ', '\t', '\r', '\n').StartsWith('<');
        if (code == 200 && !html) return null;
        string? Header(string key) => response.Headers.TryGetValues(key, out var values) ? values.FirstOrDefault()?.Trim() : null;
        bool exhausted = Header("X-RateLimit-Remaining") == "0";
        bool limited = code == 429 || code == 403 && (exhausted || !html && RateMessage(body));
        var now = DateTimeOffset.UtcNow;
        var retry = response.Headers.RetryAfter;
        var until = retry?.Delta is { } wait ? now.Add(wait) : retry?.Date;
        if (until > now.AddDays(7)) until = null;
        if (limited && exhausted && long.TryParse(Header("X-RateLimit-Reset"), out long reset)
            && reset > now.ToUnixTimeSeconds() && reset <= now.AddDays(7).ToUnixTimeSeconds())
        {
            var next = DateTimeOffset.FromUnixTimeSeconds(reset);
            if (until == null || next > until) until = next;
        }
        string? retryHint = until > now && until <= now.AddDays(7)
            ? $"Повторите после {until.Value.LocalDateTime:dd.MM в HH:mm:ss}." : null;
        string reason = limited ? "Лимит запросов. " + (retryHint ?? "Повторите через минуту или позже.")
            : html ? "Получена веб-страница. Проверьте вход в сеть и прокси."
            : code == 403 ? "Доступ запрещён. " + (retryHint ?? "Сравните сеть и настройки VPN на устройствах.")
            : code is >= 300 and < 400 ? "Перенаправление. Проверьте вход в сеть и прокси."
            : code == 404 ? "Выпуск не найден. Откройте список версий."
            : retryHint ?? "Не удалось получить версию. Повторите позже.";
        return $"HTTP {code} · {reason}";
    }

    internal string? Report => Error == null ? null :
        $"Коробки · Windows {Installed}\nПроверка обновлений GitHub · {_prefs.Attempt?.LocalDateTime:dd.MM.yyyy HH:mm:ss}\n{Error}";

    // The form and the settings dialog share one in-flight request on the UI context.
    internal async Task CheckAsync(bool manual, CancellationToken stop)
    {
        var now = DateTimeOffset.UtcNow;
        if (Busy || stop.IsCancellationRequested) return;
        if (!manual && (!Automatic || (_prefs.Attempt is { } last && now >= last && now - last < TimeSpan.FromDays(1)))) return;
        Busy = true;
        Error = null;
        Changed?.Invoke();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases/latest");
            request.Headers.UserAgent.ParseAdd("BoxInventory-Windows");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await _client.SendAsync(request, stop);
            byte[] body = await response.Content.ReadAsByteArrayAsync(stop);
            Error = ResponseIssue(response, body);
            if (Error != null) return;
            using var json = JsonDocument.Parse(body);
            Available = ReadRelease(json.RootElement, Installed);
            _prefs = _prefs with { Checked = now, PendingTag = Available == null ? null : $"v{Available}" };
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
        catch (OperationCanceledException) { Error = "GitHub не ответил вовремя. Повторите проверку позже."; }
        catch (HttpRequestException e) when (e.StatusCode != null)
        {
            Error = $"GitHub ответил HTTP {(int)e.StatusCode}. Повторите проверку позже.";
        }
        catch (HttpRequestException) { Error = "Нет связи с GitHub. Проверьте сеть и повторите попытку."; }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException
            or InvalidDataException or FormatException or IOException)
        {
            Error = "Не удалось подтвердить выпуск для Windows. Попробуйте позже.";
        }
        finally
        {
            Busy = false;
            if (!stop.IsCancellationRequested)
            {
                _prefs = _prefs with { Attempt = now };
                try { Save(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                Changed?.Invoke();
            }
        }
    }
}
