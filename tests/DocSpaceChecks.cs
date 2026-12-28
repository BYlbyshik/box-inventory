using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BoxInventory.Windows;

internal static class DocSpaceChecks
{
    private const string Portal = "https://inventory.example.test";
    private const string Key = "demo-for-tests";
    private const string Record = "boxinv-sync-v1-1bcd2345-1234-4567-8212-1c567234bcde.bin";

    internal static async Task Run()
    {
        await ExistingAndDownloads();
        await CreatePath();
        await DirectFolder();
        await DuplicatesAndErrors();
        Console.WriteLine("OK  DocSpace API keys, folder paths, duplicate names, pagination and signed downloads");
    }

    private static async Task ExistingAndDownloads()
    {
        using var client = new HttpClient(new Script(
            ("GET @my?count=1", Root(10)),
            ("GET 10/subfolders", Children((21, "коробки"))),
            ("GET 21?count=1&withSubFolders=false", Root(21)),
            ("GET 21?count=100&withSubFolders=false&startIndex=0", Json(new
            {
                files = new[] { new { title = "Other.txt", id = 12 } }, folders = new[] { new { id = 34 } }, total = 3
            })),
            ("GET 21?count=100&withSubFolders=false&startIndex=2", Json(new
            {
                files = new[] { new { title = Record, id = 33 } }, folders = Array.Empty<object>(), total = 3
            })),
            ("GET file/33/presigneduri", Json("https://cdn.example.test/start")),
            ("GET https://cdn.example.test/start", Redirect()),
            ("GET https://cdn.example.test/end", new HttpResponseMessage { Content = new ByteArrayContent([8, 3]) })));
        var login = await PortalCloud.Connect(Portal, "  bearer  " + Key + "  ", "", default, client);
        Require(login.Folder == "21" && login.FolderPath == "Коробки" && !login.ToString().Contains(Key));
        var cloud = new PortalCloud(login.Portal!, login.Folder!, login.Token!, client);
        var files = await cloud.List(default);
        Require(files.Count == 1 && files[Record] == "33");
        Require((await cloud.Download(files[Record], default)).SequenceEqual(new byte[] { 8, 3 }));
    }

    private static async Task CreatePath()
    {
        using var client = new HttpClient(new Script(
            ("GET @my?count=1", Root(9)),
            ("GET 9/subfolders", Children((55, "Маи\u0306"))),
            ("GET 55/subfolders", Children()),
            ("POST folder/55 Секция А", Json(new { id = 8 })),
            ("GET 55/subfolders", Children((8, "Секция А"))),
            ("GET 8/subfolders", Children()),
            ("POST folder/8 Архив", new HttpResponseMessage(HttpStatusCode.Conflict)),
            ("GET 8/subfolders", Children((78, "Архив"))),
            ("GET 78?count=1&withSubFolders=false", Root(78))));
        var login = await PortalCloud.Connect(Portal, Key, " МАЙ / Секция А \\Архив ", default, client);
        Require(login.Folder == "78" && login.FolderPath == "МАЙ/Секция А/Архив");
    }

    private static async Task DirectFolder()
    {
        using var client = new HttpClient(new Script(
            ("GET 78?count=1&withSubFolders=false", Root(78)),
            ("GET 78/subfolders", Children((789, "Инвентарь"))),
            ("GET 789?count=1&withSubFolders=false", Root(789))));
        var first = await PortalCloud.Connect(Portal, Key, "78", default, client);
        var next = await PortalCloud.Connect(Portal, Key, "78/Инвентарь", default, client);
        Require(first.Folder == "78" && first.Cache == Catalog.CacheFor("docspace:" + Portal + "/:78"));
        Require(next.Folder == "789" && first.Cache != next.Cache);
        string previous = JsonSerializer.Serialize(new { Mode = "docspace", Account = "test", Cache = first.Cache,
            Portal, Folder = "78", Token = "Bearer " + Key });
        var legacy = JsonSerializer.Deserialize<CloudLogin>(previous)!;
        Require(legacy.FolderPath == null && CloudStorage.From(legacy) is PortalCloud);
    }

    private static async Task DuplicatesAndErrors()
    {
        using var client = new HttpClient(new Script(
            ("GET 77/subfolders", Children((8, "А"), (16, "а"))),
            ("GET 77/subfolders", Children()),
            ("POST folder/77 А", Json(new { id = 16 })),
            ("GET 77/subfolders", Children((8, "А"), (16, "А"))),
            ("GET 77/subfolders", Children()),
            ("POST folder/77 А", new HttpResponseMessage(HttpStatusCode.Forbidden)),
            ("GET 77/subfolders", new HttpResponseMessage(HttpStatusCode.Unauthorized)),
            ("GET 77/subfolders", Children((-1, "А"))),
            ("GET 77?count=1&withSubFolders=false", Root(78))));
        Task<CloudLogin> Login(string path = "77/А", string key = Key, string portal = Portal) =>
            PortalCloud.Connect(portal, key, path, default, client);

        foreach (string path in new[] { "/root", "А//Б", "А/", ".", "..", "12/..", @"А\.\Б", " А|Б ", "A:B", "0", "03",
            "2147483648", "one\ntwo", new string('a', 166), string.Join("/", Enumerable.Repeat("x", 17)) })
            await Reject(Login(path));
        foreach (string key in new[] { "", "Bearer", "BEARER    ", "a b", "a\r\nh: other" })
            await Reject(Login(key: key));
        foreach (string portal in new[] { "http://example.test", "https://name@example.test", Portal + "/api", Portal + "/api/..", Portal + "?a=2" })
            await Reject(Login(portal: portal));
        await Reject(Login(), "ID");
        await Reject(Login(), "ID");
        await Reject(Login(), "создания");
        await Reject(Login(), "API-ключ");
        await Reject(Login(), "ID");
        await Reject(Login("77"), "ID");
    }

    private static async Task Reject(Task<CloudLogin> result, string? hint = null)
    {
        try { await result; }
        catch (Exception ex) when (ex is ArgumentException or InvalidDataException)
        {
            Require((hint == null || ex.Message.Contains(hint)) && !ex.Message.Contains(Key));
            return;
        }
        throw new Exception("Invalid DocSpace configuration was accepted.");
    }

    private static HttpResponseMessage Root(int id) => Json(new { current = new { id } });
    private static HttpResponseMessage Children(params (int id, string title)[] children) =>
        Json(children.Select(child => new { child.id, child.title }));
    private static HttpResponseMessage Json(object response) => new() { Content = JsonContent.Create(new { response }) };
    private static HttpResponseMessage Redirect() => new(HttpStatusCode.Found) { Headers = { Location = new Uri("/end", UriKind.Relative) } };

    private static void Require(bool ok)
    {
        if (!ok) throw new Exception("DocSpace request or response check failed.");
    }

    private sealed class Script(params (string Expected, HttpResponseMessage Reply)[] steps) : HttpMessageHandler
    {
        private int _index;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            string target = request.RequestUri!.AbsoluteUri;
            const string api = Portal + "/api/2.0/files/";
            if (target.StartsWith(api, StringComparison.Ordinal))
            {
                Require(request.Headers.Authorization?.ToString() == "Bearer " + Key);
                target = target[api.Length..];
            }
            else Require(request.Headers.Authorization == null);
            if (request.Content != null)
            {
                using var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(stop));
                Require(body.RootElement.EnumerateObject().Count() == 1);
                target += " " + body.RootElement.GetProperty("title").GetString();
            }
            var step = steps[_index++];
            Require($"{request.Method} {target}" == step.Expected);
            return step.Reply;
        }
    }
}
