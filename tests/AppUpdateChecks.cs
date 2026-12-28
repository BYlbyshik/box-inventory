using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BoxInventory.Windows;

internal static class AppUpdateChecks
{
    private const string Asset = "BoxInventory-Windows.exe";
    private const string Prefix = "https://github.com/BYlbyshik/box-inventory/releases/download/";

    private static JsonElement Release(string tag, bool draft = false, bool prerelease = false,
        string name = Asset, string? url = null, string state = "uploaded", long size = 123) =>
        JsonSerializer.SerializeToElement(new
        {
            tag_name = tag, draft, prerelease,
            assets = new[] { new { name, state, size, browser_download_url = url ?? Prefix + tag + "/" + name } }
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

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Calls++;
            Check(request.Method == HttpMethod.Get && request.RequestUri?.AbsoluteUri ==
                "https://api.github.com/repos/BYlbyshik/box-inventory/releases/latest", "Unexpected update URL");
            Check(request.Content == null && !request.Headers.Contains("Authorization")
                && !request.Headers.Contains("Cookie"), "Sent application data or credentials");
            return Task.FromResult(new HttpResponseMessage(Status) { Content = JsonContent.Create(Reply) });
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
        Console.WriteLine("OK  GitHub release version, trusted Windows asset, daily checks, opt-out and manual retry");
    }
}
