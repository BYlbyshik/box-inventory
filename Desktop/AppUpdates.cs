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

    private CancellationTokenSource? _download;
    private DateTimeOffset? _updateAttempt;
    internal bool Updating => _download != null;
    internal bool Installing { get; private set; }
    internal bool ManualDownload { get; private set; }
    internal int Percent { get; private set; }
    internal string ProgressText { get; private set; } = "";

    internal void CancelUpdate()
    {
        if (!Installing) _download?.Cancel();
    }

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

    internal static Version? ReadRelease(JsonElement release, Version current) =>
        ReadPackage(release, current)?.Version;

    internal static WindowsPackage? ReadPackage(JsonElement release, Version current)
    {
        if (release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean()) return null;
        var version = ParseTag(release.GetProperty("tag_name").GetString()) ?? throw new InvalidDataException();
        if (version <= current) return null;
        foreach (var asset in release.GetProperty("assets").EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != Asset) continue;
            long size = asset.GetProperty("size").GetInt64();
            if (size is <= 0 or > 256 * 1024 * 1024 || asset.GetProperty("state").GetString() != "uploaded"
                || asset.GetProperty("browser_download_url").GetString() != DownloadUrl(version)
                || !asset.TryGetProperty("digest", out var field) || field.GetString() is not { Length: 71 } digest
                || !digest.StartsWith("sha256:", StringComparison.Ordinal) || !digest[7..].All(Uri.IsHexDigit))
                throw new InvalidDataException();
            return new WindowsPackage(version, size, Convert.FromHexString(digest[7..]));
        }
        throw new InvalidDataException();
    }

    internal void SetAutomatic(bool value)
    {
        if (value == Automatic) return;
        var previous = _prefs;
        _prefs = _prefs with { Automatic = value };
        try { Save(); }
        catch { _prefs = previous; throw; }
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
        $"Коробки · Windows {Installed}\n{(_updateAttempt == null ? "Проверка обновлений" : "Установка обновления")} GitHub · "
        + $"{(_updateAttempt ?? _prefs.Attempt)?.LocalDateTime:dd.MM.yyyy HH:mm:ss}\n{Error}";

    // Always resolve the latest stable package again before installation. Only the tag is cached.
    private async Task<WindowsPackage?> QueryAsync(CancellationToken stop)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases/latest");
        request.Headers.UserAgent.ParseAdd("BoxInventory-Windows");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var response = await _client.SendAsync(request, stop);
        byte[] body = await response.Content.ReadAsByteArrayAsync(stop);
        Error = ResponseIssue(response, body);
        if (Error != null) return null;
        using var json = JsonDocument.Parse(body);
        var package = ReadPackage(json.RootElement, Installed);
        Available = package?.Version;
        _prefs = _prefs with { Checked = DateTimeOffset.UtcNow, PendingTag = Available == null ? null : $"v{Available}" };
        return package;
    }

    private void SaveAttempt(DateTimeOffset now)
    {
        _prefs = _prefs with { Attempt = now };
        try { Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    internal async Task<bool> UpdateAsync(CancellationToken stop, string? folder = null)
    {
        if (Busy || stop.IsCancellationRequested || Available is not { } expected) return false;
        using var stopDownload = CancellationTokenSource.CreateLinkedTokenSource(stop);
        _download = stopDownload;
        _updateAttempt = DateTimeOffset.UtcNow;
        Busy = true;
        ManualDownload = false;
        Error = null;
        Percent = 0;
        ProgressText = "Проверяем выпуск на GitHub…";
        Changed?.Invoke();
        try
        {
            var package = await QueryAsync(stopDownload.Token);
            if (package == null) return false;
            if (package.Version != expected)
            {
                Error = "Выпуск изменился. Подтвердите установку новой версии.";
                return false;
            }
            string destination = folder == null ? WindowsInstaller.CurrentFile() : Path.Combine(folder, Asset);
            if (folder != null && File.Exists(destination))
                throw new UnauthorizedAccessException();
            double megabytes = package.Size / (1024d * 1024);
            void Progress(int value)
            {
                Percent = value;
                ProgressText = value == 100 ? "Проверяем файл…" :
                    $"Загрузка · {value} % · {megabytes * value / 100:0.#} из {megabytes:0.#} МБ";
                Changed?.Invoke();
            }
            void Install()
            {
                // Another open instance may have been updated while the download was in flight.
                if (folder == null && WindowsInstaller.CurrentFile() != destination)
                    throw new UnauthorizedAccessException();
                Installing = true;
                ProgressText = "Перезапускаем «Коробки»…";
                Changed?.Invoke();
            }
            await WindowsInstaller.ApplyAsync(_client, package, destination, folder == null, Progress,
                Install, WindowsInstaller.RestartAsync, stopDownload.Token);
            return true;
        }
        catch (OperationCanceledException) when (stopDownload.IsCancellationRequested) { }
        catch (OperationCanceledException) { Error = "Загрузка прервалась. Проверьте сеть и повторите."; }
        catch (HttpRequestException e)
        {
            Error = e.StatusCode is { } code ? $"GitHub ответил HTTP {(int)code}. Повторите загрузку позже."
                : "Не удалось загрузить обновление. Проверьте сеть и повторите.";
        }
        catch (UpdateFailure e) { Error = e.Message; }
        catch (UnauthorizedAccessException)
        {
            ManualDownload = true;
            Error = "Файл занят или запись запрещена. Выберите другую папку. Старая копия останется на месте.";
        }
        catch (IOException)
        {
            ManualDownload = true;
            Error = "Проверьте свободное место или выберите другую папку. Старая копия останется на месте.";
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException
            or InvalidDataException or FormatException or ArgumentException or NotSupportedException)
        {
            Error = "Не удалось подтвердить выпуск для Windows. Проверьте обновления ещё раз.";
        }
        finally
        {
            _download = null;
            Busy = Installing = false;
            if (!stop.IsCancellationRequested)
            {
                SaveAttempt(_updateAttempt.Value);
                Changed?.Invoke();
            }
        }
        return false;
    }

    // The form and the settings dialog share one in-flight request on the UI context.
    internal async Task CheckAsync(bool manual, CancellationToken stop)
    {
        var now = DateTimeOffset.UtcNow;
        if (Busy || stop.IsCancellationRequested) return;
        if (!manual && (!Automatic || (_prefs.Attempt is { } last && now >= last && now - last < TimeSpan.FromDays(1)))) return;
        Busy = true;
        ManualDownload = false;
        _updateAttempt = null;
        Error = null;
        Changed?.Invoke();
        try
        {
            await QueryAsync(stop);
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
                SaveAttempt(now);
                Changed?.Invoke();
            }
        }
    }
}
