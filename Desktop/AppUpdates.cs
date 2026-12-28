using System.Net;
using System.Text.Json;

namespace BoxInventory.Windows;

// A release is only offered after validating the exact Windows asset. Never persist or launch a URL from a response.
internal sealed class AppUpdates
{
    private const string Repository = "BYlbyshik/box-inventory";
    private const string Asset = "BoxInventory-Windows.exe";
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
        $"https://github.com/{Repository}/releases/download/v{version}/{Asset}";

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
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(stop));
            Available = ReadRelease(json.RootElement, Installed);
            _prefs = _prefs with { Checked = now, PendingTag = Available == null ? null : $"v{Available}" };
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { return; }
        catch (OperationCanceledException) { Error = "GitHub не ответил вовремя. Повторите проверку позже."; }
        catch (HttpRequestException e) when (e.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests)
        {
            Error = "GitHub ограничил запросы. Повторите проверку позже.";
        }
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
