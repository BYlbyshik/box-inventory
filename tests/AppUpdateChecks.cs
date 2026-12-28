using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using BoxInventory.Windows;

internal static class AppUpdateChecks
{
    private const string Asset = "BoxInventory-Windows.exe";
    private const string Prefix = "https://github.com/BYlbyshik/box-inventory/releases/download/";

    private static JsonElement Release(string tag, bool draft = false, bool prerelease = false,
        string name = Asset, string? url = null, string state = "uploaded", long size = 123,
        string? digest = "sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef") =>
        JsonSerializer.SerializeToElement(new
        {
            tag_name = tag, draft, prerelease,
            assets = new[] { new { name, state, size, digest, browser_download_url = url ?? Prefix + tag + "/" + name } }
        });

    private static void Check(bool success, string detail)
    {
        if (!success) throw new InvalidOperationException(detail);
    }

    private sealed class GitHub : HttpMessageHandler
    {
        internal int Calls;
        internal JsonElement Reply;
        internal HttpStatusCode Status = HttpStatusCode.OK;
        internal HttpContent? Body;
        internal Dictionary<string, string?> Headers = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Calls++;
            Check(request.Method == HttpMethod.Get && request.RequestUri?.AbsoluteUri ==
                "https://api.github.com/repos/BYlbyshik/box-inventory/releases/latest", "Unexpected update URL");
            Check(request.Content == null && !request.Headers.Contains("Authorization")
                && !request.Headers.Contains("Cookie"), "Sent application data or credentials");
            var response = new HttpResponseMessage(Status) { Content = Body ?? JsonContent.Create(Reply) };
            foreach (var (key, value) in Headers)
                if (value != null) response.Headers.TryAddWithoutValidation(key, value);
            return Task.FromResult(response);
        }
    }

    internal static async Task Run(string directory)
    {
        var current = new Version(1, 9, 0);
        Check(AppUpdates.ReadRelease(Release("v1.10.0"), current) == new Version(1, 10, 0), "Numeric version comparison");
        foreach (var release in new[] { Release("v1.8.0"), Release("v1.9.0"), Release("v2.0.0", draft: true),
                     Release("v2.0.0", prerelease: true) })
            Check(AppUpdates.ReadRelease(release, current) == null, "Old or unpublished version offered");

        foreach (var bad in new[]
        {
            Release("v1.10"), Release("v1.10.0.1"), Release("v1.10.0-beta"), Release("v01.10.0"), Release("v1.10.0/.."),
            Release("v2.0.0", name: "BoxInventory.apk"), Release("v2.0.0", state: "starter"),
            Release("v2.0.0", digest: null), Release("v2.0.0", digest: "sha256:bad"),
            Release("v2.0.0", digest: "sha256:" + new string('x', 64)), Release("v2.0.0", size: long.MaxValue),
            Release("v2.0.0", size: 0), Release("v2.0.0", url: "https://other.example.test/" + Asset),
            Release("v2.0.0", url: Prefix + "v1.0.0/" + Asset)
        })
        {
            try { AppUpdates.ReadRelease(bad, current); }
            catch (InvalidDataException) { continue; }
            throw new Exception("Untrusted update accepted.");
        }

        string path = Path.Combine(directory, "updates.json");
        var next = new Version(AppUpdates.Installed.Major + 1, 0, 0);
        var mock = new GitHub { Reply = Release("v" + next) };
        using var client = new HttpClient(mock);
        var updates = new AppUpdates(path, client);
        await updates.CheckAsync(manual: false, default);
        Check(mock.Calls == 1 && updates.Available == next && updates.Error == null, "Initial update check");
        Check(AppUpdates.DownloadUrl(next) == Prefix + "v" + next + "/" + Asset, "Windows download link");
        var restarted = new AppUpdates(path, client);
        await restarted.CheckAsync(manual: false, default);
        Check(mock.Calls == 1 && restarted.Available == next, "Daily check cache");
        mock.Status = HttpStatusCode.TooManyRequests;
        await restarted.CheckAsync(manual: true, default);
        Check(mock.Calls == 2 && restarted.Error != null && !restarted.Busy, "Manual retry or throttling");
        File.WriteAllText(path, JsonSerializer.Serialize(new { Automatic = true, Attempt = DateTimeOffset.UtcNow.AddDays(-2) }));
        restarted = new AppUpdates(path, client);
        await restarted.CheckAsync(manual: false, default);
        Check(mock.Calls == 3, "Expired check was skipped");
        restarted.SetAutomatic(false);
        restarted = new AppUpdates(path, client);
        await restarted.CheckAsync(manual: false, default);
        Check(!restarted.Automatic && mock.Calls == 3, "Disabled checks");
        mock.Status = HttpStatusCode.OK;
        mock.Reply = Release("v" + AppUpdates.Installed);
        await restarted.CheckAsync(manual: true, default);
        Check(mock.Calls == 4 && restarted.Error == null && restarted.Available == null, "Manual update with automatic checks off");
        File.WriteAllText(path, "{\"PendingTag\":\"v9.9.9/path\"}");
        Check(new AppUpdates(path, client).Available == null, "Untrusted cached version accepted");
        File.WriteAllText(path, JsonSerializer.Serialize(new { PendingTag = $"v{next}" }));
        restarted = new AppUpdates(path, client);
        var changed = new Version(next.Major, 1, 0);
        mock.Reply = Release($"v{changed}");
        Check(!await restarted.UpdateAsync(default) && restarted.Available == changed && !restarted.Updating
            && restarted.Error?.Contains("изменился") == true && mock.Calls == 5, "Cached tag bypassed fresh confirmation");
        mock.Reply = Release($"v{changed}", digest: null);
        Check(!await restarted.UpdateAsync(default) && !restarted.Busy && restarted.Error != null && mock.Calls == 6,
            "Missing asset digest allowed");
        mock.Reply = Release($"v{changed}");
        var occupied = Path.Combine(directory, Asset);
        File.WriteAllText(occupied, "Already there");
        Check(!await restarted.UpdateAsync(default, directory) && restarted.ManualDownload
            && File.ReadAllText(occupied) == "Already there", "Existing file in fallback directory changed");
        await Install(directory);
        await Diagnostics(directory);
        Console.WriteLine("OK  GitHub release version, trusted Windows asset, daily checks, opt-out and manual retry");
    }

    private sealed class Download(byte[] data, string? redirect = null) : HttpMessageHandler
    {
        internal int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Check(request.Method == HttpMethod.Get && request.Content == null && !request.Headers.Contains("Authorization")
                && !request.Headers.Contains("Cookie"), "Unexpected payload or credentials in asset request");
            Calls++;
            if (Calls == 1)
                Check(request.RequestUri!.AbsoluteUri.StartsWith(Prefix, StringComparison.Ordinal), "Wrong asset origin");
            else Check(request.RequestUri!.AbsoluteUri == redirect, "Unexpected redirect");
            if (Calls == 1 && redirect != null)
            {
                var response = new HttpResponseMessage(HttpStatusCode.Found);
                response.Headers.Location = new Uri(redirect);
                return Task.FromResult(response);
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(data) });
        }
    }

    private static async Task Install(string directory)
    {
        var test = Directory.CreateDirectory(Path.Combine(directory, "обновление 19")).FullName;
        string file = Path.Combine(test, Asset);
        const string old = "Previous version";
        File.WriteAllText(file, old);
        byte[] bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, Asset));
        var release = new WindowsPackage(AppUpdates.Installed, bytes.Length, SHA256.HashData(bytes));
        bool Clean() => Directory.GetFiles(test).SequenceEqual(new[] { file }) && File.ReadAllText(file) == old;
        async Task Fail(WindowsPackage package, string? redirect = null, bool cancel = false,
            bool stage = false, bool replace = true)
        {
            var handler = new Download(bytes, redirect);
            using var client = new HttpClient(handler);
            using var stop = new CancellationTokenSource();
            bool called = false;
            try
            {
                await WindowsInstaller.ApplyAsync(client, package, file, replace,
                    value => { if (cancel && value > 0) stop.Cancel(); }, () => { },
                    (path, id) => { called = true; throw new UpdateFailure("Injected launch failure"); }, stop.Token);
                throw new Exception("Invalid update was installed");
            }
            catch (Exception e) when (e is UpdateFailure || (cancel && e is OperationCanceledException)
                || (!replace && e is IOException))
            {
                Check(called == stage && handler.Calls == 1 && Clean(), "Unsafe replace, redirect or rollback failure");
            }
        }

        foreach (var target in new[] { "https://github.com.evil.example/file", "http://objects.githubusercontent.com/file",
                     "https://release-assets.githubusercontent.com:8443/file", "https://token@release-assets.githubusercontent.com/file" })
            await Fail(release, target);
        await Fail(release with { Hash = new byte[32] });
        await Fail(release with { Size = bytes.Length + 1 });
        await Fail(release with { Version = new Version(100, 0, 0) });
        await Fail(release, cancel: true);
        await Fail(release, stage: true);
        await Fail(release, replace: false);

        using var fallback = new HttpClient(new Download(bytes));
        string other = Path.Combine(test, "alternative.exe");
        await WindowsInstaller.ApplyAsync(fallback, release, other, false, _ => { }, () => { },
            (path, id) => Task.CompletedTask, default);
        Check(File.ReadAllBytes(other).SequenceEqual(bytes) && File.ReadAllText(file) == old, "Unsafe alternate installation");

        var valid = new Download(bytes, "https://release-assets.githubusercontent.com/release?signature=do-not-log");
        using var success = new HttpClient(valid);
        var progress = new List<int>();
        bool ready = false;
        await WindowsInstaller.ApplyAsync(success, release, file, true, progress.Add, () => ready = true,
            (path, id) =>
            {
                Check(ready && path == file && File.ReadAllBytes(path).SequenceEqual(bytes), "Wrong installed application");
                Check(File.ReadAllText(Directory.GetFiles(test, "*.backup").Single()) == old, "Missing launch backup");
                return Task.CompletedTask;
            }, default);
        Check(valid.Calls == 2 && progress.First() == 0 && progress.Last() == 100 &&
            progress.SequenceEqual(progress.Distinct().Order()), "No progress or unsupported redirect");
        Console.WriteLine("OK  In-app EXE staging, redirects, SHA-256, version, cancellation, collision and rollback");
    }

    private static async Task Diagnostics(string directory)
    {
        const string privateText = "Secret-portal-10.0.0.1";
        var mock = new GitHub { Status = HttpStatusCode.Forbidden };
        using var client = new HttpClient(mock);
        var updates = new AppUpdates(Path.Combine(directory, "update-issues.json"), client);
        async Task<string> Given(string body, string? remaining = null, string? reset = null, string? retry = null,
            string type = "application/json", HttpStatusCode code = HttpStatusCode.Forbidden)
        {
            mock.Status = code;
            mock.Body = new StringContent(body, System.Text.Encoding.UTF8, type);
            mock.Headers = new() {
                ["X-RateLimit-Remaining"] = remaining, ["X-RateLimit-Reset"] = reset, ["Retry-After"] = retry
            };
            await updates.CheckAsync(manual: true, default);
            string report = updates.Report ?? throw new Exception("Missing update issue");
            Check(report.Contains("GitHub") && report.Contains("HTTP " + (int)code) &&
                !report.Contains(privateText), "Unsafe update report");
            return updates.Error!;
        }
        const string denied = "{\"message\":\"" + privateText + "\"}";
        string refusal = await Given(denied, retry: privateText);
        Check(refusal.Contains("запрещён") && !refusal.Contains("Лимит"), "Unconfirmed limit");
        string html = "<html>" + privateText;
        Check((await Given(html, type: "text/html")).Contains("веб-страница"), "HTML denial");
        Check((await Given(html, code: HttpStatusCode.OK)).Contains("веб-страница"), "HTML login");
        string reset = DateTimeOffset.UtcNow.AddMinutes(22).ToUnixTimeSeconds().ToString();
        string limited = await Given(denied, "0", reset);
        Check(limited.Contains("Лимит") && limited.Contains("после"), "Primary limit");
        Check(!(await Given(denied, "8", reset)).Contains("после"), "Reset without exhausted quota");
        Check((await Given("{\"message\":\"You have exceeded a secondary rate limit. " + privateText + "\"}",
            retry: "120")).Contains("после"), "Secondary delay");
        Check((await Given(denied, retry: DateTimeOffset.UtcNow.AddMinutes(2).ToString("R"))).Contains("после"),
            "HTTP date");
        Check((await Given(denied, "0", "9999999999999999", privateText)).Contains("Лимит"), "Malformed reset time");
        Check((await Given(denied, code: HttpStatusCode.TooManyRequests)).Contains("Лимит"), "Too many requests");
        Check(AppUpdates.ReleasesUrl == "https://github.com/BYlbyshik/box-inventory/releases", "Release history link");
        Console.WriteLine("OK  Safe GitHub reports for access denial, HTML responses, confirmed limits and retry times");
    }
}
