using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BoxInventory.Windows;

internal static class DocSpaceChecks
{
    private const string Portal = "https://inventory.example.test";
    private const string Key = "demo-for-tests";
    private const string RecordId = "1bcd2345-1234-4567-8212-1c567234bcde";
    private const string Record = "boxinv-sync-v1-" + RecordId + ".bin";
    private static readonly byte[] Payload = JsonSerializer.SerializeToUtf8Bytes(new
    {
        version = 1, id = RecordId, clock = 2,
        @event = new { box = "c9024cda-52bd-46cc-b521-1689ce601eba", deleted = true, name = "Коробка удалена", place = "" }
    });

    internal static async Task Run()
    {
        await ExistingAndDownloads();
        await CreatePath();
        await DirectFolder();
        await DuplicatesAndErrors();
        await ReadOnlyCheck();
        await Diagnostics();
        await AccessReports();
        await DownloadErrors();
        await RenewDownloadLinks();
        await PortalHandlerDownloads();
        await DeletionUploads();
        Console.WriteLine("OK  Append-only DocSpace and Drive deletion uploads, write refusals and redirect isolation");
        Console.WriteLine("OK  DocSpace handler authorization, exact file and origin, redirect isolation and safe reports");
        Console.WriteLine("OK  Signed link renewal, cancellation, bounded retries and credential isolation");
        Console.WriteLine("OK  DocSpace read-only checks, safe diagnostics, API keys, folder paths, pagination and downloads");
    }

    private static async Task DeletionUploads()
    {
        const string upload = "POST 77/upload";
        var portal = new Script(
            (upload, Json(new[] { new { id = 42, title = Record } })),
            (upload, ApiDenial()),
            (upload, Redirect()),
            (upload, Json(Array.Empty<object>())),
            (upload, Json(new[] { new { id = 0 } })),
            (upload, Json(new[] { new { id = 43, title = Key } })));
        using var portalHttp = new HttpClient(portal);
        var docSpace = new PortalCloud(Portal, "77", "Bearer " + Key, portalHttp);
        Task Upload() => docSpace.UploadDeletion(Record, Payload, default);
        await Upload();
        var denied = await Reject(Upload(), "на запись");
        Require(denied.Step == PortalStep.Upload && denied.Folder == 77 && denied.Status == HttpStatusCode.Forbidden
            && denied.Report.Contains("об удалении") && !denied.Report.Contains(Record));
        await Reject(Upload(), "перенаправил");
        for (int i = 0; i < 3; i++) await Reject(Upload(), "не подтвердил");

        var google = new DriveScript(
            new() { Content = JsonContent.Create(new { id = "test-id", name = Record }) },
            new(HttpStatusCode.Forbidden) { Content = new StringContent(Key), ReasonPhrase = Key },
            Redirect(), new() { Content = JsonContent.Create(new { error = Key }) },
            new() { Content = new StringContent("<html>" + Key + "</html>") });
        using var driveHttp = new HttpClient(google);
        var drive = new DriveCloud("client", "secret", "refresh", driveHttp);
        await drive.UploadDeletion(Record, Payload, default);
        foreach (var status in new[] { HttpStatusCode.Forbidden, HttpStatusCode.Found })
        {
            try { await drive.UploadDeletion(Record, Payload, default); throw new Exception("Drive accepted a refusal."); }
            catch (HttpRequestException e) { Require(e.StatusCode == status && !e.ToString().Contains(Key)); }
        }
        for (int i = 0; i < 2; i++)
        {
            try { await drive.UploadDeletion(Record, Payload, default); throw new Exception("Drive accepted a missing file ID."); }
            catch (InvalidDataException e) { Require(e.Message.Contains("не подтвердил") && !e.ToString().Contains(Key)); }
        }
        foreach (CloudStorage cloud in new CloudStorage[] { docSpace, drive })
        {
            try { await cloud.UploadDeletion(Record, Payload, new CancellationToken(true)); throw new Exception("Ignored cancellation."); }
            catch (OperationCanceledException) { }
            try { await cloud.UploadDeletion("../" + Record, Payload, default); throw new Exception("Accepted a path."); }
            catch (InvalidDataException) { }
        }
        Require(portal.Calls == 6 && google.Calls == 6);
    }

    private sealed class DriveScript(params HttpResponseMessage[] uploads) : HttpMessageHandler
    {
        internal int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Require(request.Method == HttpMethod.Post);
            if (++Calls == 1)
            {
                Require(request.RequestUri!.AbsoluteUri == "https://oauth2.googleapis.com/token"
                    && request.Headers.Authorization == null && request.Content is FormUrlEncodedContent);
                return new() { Content = JsonContent.Create(new { access_token = Key, expires_in = 3600 }) };
            }
            Require(request.RequestUri!.AbsoluteUri == "https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart"
                && request.Headers.Authorization?.ToString() == "Bearer " + Key);
            var body = (MultipartContent)request.Content!;
            Require(body.Headers.ContentType?.MediaType == "multipart/related" && body.Count() == 2);
            using var metadata = JsonDocument.Parse(await body.First().ReadAsByteArrayAsync(stop));
            Require(body.First().Headers.ContentType?.MediaType == "application/json"
                && metadata.RootElement.GetProperty("name").GetString() == Record
                && metadata.RootElement.GetProperty("parents").EnumerateArray().Single().GetString() == "appDataFolder");
            Require(body.Last().Headers.ContentType?.MediaType == "application/octet-stream"
                && (await body.Last().ReadAsByteArrayAsync(stop)).SequenceEqual(Payload));
            return uploads[Calls - 2];
        }
    }

    private static async Task ExistingAndDownloads()
    {
        using var client = new HttpClient(new Script(
            ("GET @my?count=1", Root(10)),
            ("GET 10/subfolders", Children((21, "коробки"))),
            ("GET 21?count=1&withSubFolders=false", Root(21)),
            ("GET 21?count=100&withSubFolders=false&startIndex=0", Json(new
            {
                current = new { id = 21 },
                files = new[] { new { title = "Other.txt", id = 12 } }, folders = new[] { new { id = 34 } }, total = 3
            })),
            ("GET 21?count=100&withSubFolders=false&startIndex=2", Json(new
            {
                current = new { id = 21 },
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
            ("POST folder/77 А", ApiDenial()),
            ("GET 77/subfolders", new HttpResponseMessage(HttpStatusCode.Unauthorized)),
            ("GET 77/subfolders", Children((-1, "А"))),
            ("GET 77?count=1&withSubFolders=false", Root(78))));
        Task<CloudLogin> Login(string path = "77/А", string key = Key, string portal = Portal) =>
            PortalCloud.Connect(portal, key, path, default, client);

        foreach (string path in new[] { "/root", "А//Б", "А/", ".", "..", "12/..", @"А\.\Б", " А|Б ", "A:B", "0", "03",
            "2147483648", "one\ntwo", new string('a', 166), string.Join("/", Enumerable.Repeat("x", 17)) })
            Require((await Reject(Login(path))).Field == PortalField.Folder);
        foreach (string key in new[] { "", "Bearer", "BEARER    ", "a b", "a\r\nh: other" })
            Require((await Reject(Login(key: key))).Field == PortalField.Key);
        foreach (string portal in new[] { "http://example.test", "https://name@example.test", Portal + "/api", Portal + "/api/..", Portal + "?a=2" })
            Require((await Reject(Login(portal: portal))).Field == PortalField.Portal);
        await Reject(Login(), "ID");
        await Reject(Login(), "ID");
        var creation = await Reject(Login(), "создания");
        Require(creation.Step == PortalStep.Create && creation.Status == HttpStatusCode.Forbidden);
        await Reject(Login(), "API-ключ");
        Require((await Reject(Login())).Step == PortalStep.Search);
        await Reject(Login("77"), "ID");
    }

    private static async Task ReadOnlyCheck()
    {
        var steps = new List<PortalStep>();
        using var client = new HttpClient(new Script(
            ("GET @my?count=1", Root(10)),
            ("GET 10/subfolders", Children((21, "Коробки"))),
            ("GET 21/subfolders", Children()),
            ("GET 77?count=1&withSubFolders=false", Root(77))));
        var missing = await PortalCloud.Check(Portal, Key, "Коробки/новая/папка", default, client, steps.Add);
        Require(missing == null && steps.SequenceEqual([PortalStep.Input, PortalStep.Documents, PortalStep.Search, PortalStep.Search]));
        var found = await PortalCloud.Check(Portal, Key, "77", default, client);
        Require(found?.Folder == "77");
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        try { await PortalCloud.Check(Portal, Key, "", stop.Token, client); }
        catch (OperationCanceledException) { return; }
        throw new Exception("Cancellation was reported as a connection failure.");
    }

    private static async Task Diagnostics()
    {
        foreach (var (code, hint) in new (int, string)[]
        {
            (302, "перенаправил"), (401, "API-ключ"), (403, "без пояснения причины"), (404, "гостевой доступ"),
            (429, "много запросов"), (500, "стороне сервера"), (503, "стороне сервера"), (504, "не успел")
        })
        {
            using var client = new HttpClient(new Script(("GET @my?count=1", new HttpResponseMessage((HttpStatusCode)code)
                { Content = new StringContent(Key), ReasonPhrase = Key })));
            var failure = await Reject(PortalCloud.Check(Portal, Key, "", default, client), hint);
            Require(failure.Step == PortalStep.Documents && failure.Stage.Contains($"HTTP {code}"));
            if (code == 401) Require(failure.Field == PortalField.Key);
        }
        using var broken = new HttpClient(new Script(
            ("GET @my?count=1", new HttpResponseMessage { Content = new StringContent($"<html>{Key}</html>") }),
            ("GET @my?count=1", Json(new { unexpected = Key })),
            ("GET 77?count=1&withSubFolders=false", new HttpResponseMessage(HttpStatusCode.NotFound)),
            ("GET 77?count=100&withSubFolders=false&startIndex=0", ApiDenial())));
        for (int i = 0; i < 2; i++)
        {
            var malformed = await Reject(PortalCloud.Check(Portal, Key, "", default, broken), "Ответ");
            Require(malformed.Status == HttpStatusCode.OK && malformed.Field == PortalField.Portal);
        }
        var folder = await Reject(PortalCloud.Check(Portal, Key, "77", default, broken), "ID");
        Require(folder.Step == PortalStep.Folder && folder.Field == PortalField.Folder);
        var list = await Reject(new PortalCloud(Portal, "77", "Bearer " + Key, broken).List(default), "чтение папки");
        Require(list.Step == PortalStep.List);
        using var wrong = new HttpClient(new Script(("GET 77?count=100&withSubFolders=false&startIndex=0", Root(78))));
        var mismatch = await Reject(new PortalCloud(Portal, "77", "Bearer " + Key, wrong).List(default), "другую папку");
        Require(mismatch.Field == PortalField.Folder && mismatch.Step == PortalStep.List);
        foreach (var (exception, hint) in new (Exception, string)[]
        {
            (new HttpRequestException(HttpRequestError.NameResolutionError, Key), "DNS"),
            (new HttpRequestException(HttpRequestError.SecureConnectionError, Key), "TLS"),
            (new HttpRequestException(HttpRequestError.ConnectionError, Key), "Нет связи"),
            (new TaskCanceledException(Key), "время ожидания")
        })
        {
            using var client = new HttpClient(new Failure(exception));
            var failure = await Reject(PortalCloud.Check(Portal, Key, "", default, client), hint);
            Require(failure.Status == null && failure.Step == PortalStep.Documents);
        }
        var storage = PortalIssue.From(new IOException(Key), PortalStep.Save);
        Require(storage.Hint.Contains("Windows") && !storage.Message.Contains(Key));
        var cache = PortalIssue.From(new JsonException(Key), PortalStep.Local);
        Require(cache.Title.Contains("данные базы") && !cache.Message.Contains(Key));
    }

    private static async Task AccessReports()
    {
        const string mark = "66BB4 076AF";
        Require(PortalCloud.KeyMark(Key) == mark && PortalCloud.KeyMark(" bearer  " + Key + " ") == mark);
        Require(PortalCloud.KeyMark("") == null && PortalCloud.KeyMark("a b") == null);
        const string target = "GET 77?count=1&withSubFolders=false";
        static HttpResponseMessage Forbidden(string type, string body) => new(HttpStatusCode.Forbidden)
            { Content = new StringContent(body, null, type), ReasonPhrase = Key };
        var limit = Forbidden("application/json", "{}");
        limit.Headers.Add("X-RateLimit-Remaining", "0");
        var retry = Forbidden("text/plain", Key);
        retry.Headers.RetryAfter = new(TimeSpan.FromMinutes(1));
        var challenge = Forbidden("text/html", Key);
        challenge.Headers.Add("cf-mitigated", "challenge");
        using var client = new HttpClient(new Script(
            (target, Root(77)),
            ("GET @my?count=1", Root(10)),
            ("GET 10/subfolders", Forbidden("application/problem+json", "{\"secret\":\"" + Key + "\"}")),
            ("GET 77/subfolders", Children((81, "Склад"))),
            ("GET 81?count=1&withSubFolders=false", Forbidden("text/plain", "  <!DOCTYPE html>" + Portal + Key)),
            (target, challenge), (target, limit), (target, retry), (target, Forbidden("text/plain", Key)),
            (target, Forbidden("application/json", "<html>" + Key)), ("GET @my?count=1", ApiDenial())));
        var trace = new PortalTrace();
        await PortalCloud.Check(Portal, Key, "77", default, client, trace: trace);
        string report = trace.SuccessReport(true);
        Require(report.Contains("Windows") && report.Contains("HTTP 200 · JSON") && report.Contains("ID 77")
            && !report.Contains(Key) && !report.Contains(mark) && !report.Contains("example.test"));
        var lookup = await Reject(PortalCloud.Check(Portal, Key, "Склад", default, client), "ID");
        Require(lookup.LastSuccess == PortalStep.Documents && lookup.Step == PortalStep.Search && lookup.Folder == 10
            && lookup.Report.Contains("Родительская папка · ID 10") && lookup.Report.Contains("HTTP 403 · JSON"));
        var html = await Reject(PortalCloud.Check(Portal, Key, "77/Склад", default, client), "VPN");
        Require(html.Step == PortalStep.Folder && html.LastSuccess == PortalStep.Search && html.Folder == 81
            && html.Format == "HTML" && !html.Report.Contains("Склад"));
        Task<CloudLogin?> Direct() => PortalCloud.Check(Portal, Key, "77", default, client);
        await Reject(Direct(), "в браузере");
        await Reject(Direct(), "Лимит запросов");
        Require((await Reject(Direct(), "повторить позже")).Report.Contains("1 мин."));
        var plain = await Reject(Direct(), "метку ключа");
        Require(plain.LastSuccess == null && plain.Format == "Текст" && plain.Folder == 77 && plain.Field == PortalField.None);
        Require((await Reject(Direct(), "VPN")).Format == "HTML");
        var reset = await Reject(PortalCloud.Check(Portal, Key, "", default, client, trace: trace), "доступа");
        Require(reset.LastSuccess == null && reset.Folder == null);
    }

    private static async Task DownloadErrors()
    {
        const string signed = "https://cdn.example.test/path?secret=" + Key;
        using var client = new HttpClient(new Script(
            ("GET file/1/presigneduri", ApiDenial()),
            ("GET file/1/presigneduri", Json(signed)),
            ("GET " + signed, new HttpResponseMessage(HttpStatusCode.Forbidden)),
            ("GET file/1/presigneduri", Json(signed)),
            ("GET " + signed, new HttpResponseMessage(HttpStatusCode.Forbidden)),
            ("GET file/1/presigneduri", Json(signed)),
            ("GET " + signed, new HttpResponseMessage(HttpStatusCode.Unauthorized)),
            ("GET file/1/presigneduri", Json(signed)),
            ("GET " + signed, new HttpResponseMessage(HttpStatusCode.Unauthorized)),
            ("GET file/1/presigneduri", Json(signed)),
            ("GET " + signed, new HttpResponseMessage { Content = new StringContent(Key, null, "text/html") })));
        var cloud = new PortalCloud(Portal, "77", "Bearer " + Key, client);
        Require((await Reject(cloud.Download("1", default), "скачивание")).Step == PortalStep.Link);
        var denied = await Reject(cloud.Download("1", default), "ссылку");
        Require(denied.LastSuccess == PortalStep.Link && denied.Folder == 77 && denied.Status == HttpStatusCode.Forbidden);
        Require(denied.FileId == 1 && denied.Report.Contains("Файл · ID 1") && denied.Report.Contains("Другой сервер")
            && denied.Report.Contains("Повтор после HTTP 403") && denied.Title.Contains("новую ссылку"));
        var expired = await Reject(cloud.Download("1", default), "ссылку");
        Require(expired.Step == PortalStep.Download && !expired.Message.Contains("API-ключ"));
        Require((await Reject(cloud.Download("1", default), "скачивании")).Step == PortalStep.Download);

        using var malformed = new HttpClient(new Script(
            ("GET 77?count=100&withSubFolders=false&startIndex=0", Json(new
            {
                current = new { id = 77 },
                files = new[] { new { title = Record, id = 1 } }, folders = Array.Empty<object>(), total = 1
            })),
            ("GET file/1/presigneduri", Json(signed)),
            ("GET " + signed, new HttpResponseMessage { Content = new StringContent(Key) })));
        var directory = Directory.CreateTempSubdirectory("inventory-docspace-");
        try
        {
            var catalog = new Catalog(directory.FullName);
            var result = catalog.Pull(new PortalCloud(Portal, "77", "Bearer " + Key, malformed), default);
            Require((await Reject(result, "файл из DocSpace")).Step == PortalStep.Download);
            Require(!directory.EnumerateFiles().Any());
        }
        finally { directory.Delete(); }
    }

    private static async Task RenewDownloadLinks()
    {
        const string lookup = "GET file/33/presigneduri";
        const string first = Portal + "/stream?ticket=" + Key;
        const string second = "https://cdn.example.test/content?signature=renewed";
        foreach (var status in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden, HttpStatusCode.Gone })
        {
            using var client = new HttpClient(new Script(
                (lookup, Json(first)), ("GET " + first, new HttpResponseMessage(status)),
                (lookup, Json(second)), ("GET " + second, new HttpResponseMessage { Content = new ByteArrayContent([9, 3]) })));
            var cloud = new PortalCloud(Portal, "77", "Bearer " + Key, client);
            Require((await cloud.Download("33", default)).SequenceEqual(new byte[] { 9, 3 }));
        }

        using var rejected = new HttpClient(new Script(
            (lookup, Json(first)), ("GET " + first, new HttpResponseMessage(HttpStatusCode.Gone)),
            (lookup, Json(second)), ("GET " + second, Redirect()),
            ("GET https://cdn.example.test/end", ApiDenial()),
            (lookup, Json(first)), ("GET " + first, ApiDenial()), (lookup, ApiDenial())));
        var storage = new PortalCloud(Portal, "77", "Bearer " + Key, rejected);
        var redirected = await Reject(storage.Download("33", default), "новую ссылку");
        Require(redirected.Status == HttpStatusCode.Forbidden && redirected.Report.Contains("Переходов 1")
            && redirected.Report.Contains("Повтор после HTTP 410") && !redirected.Report.Contains("renewed"));
        var refused = await Reject(storage.Download("33", default), "скачивание");
        Require(refused.Step == PortalStep.Link && refused.LastSuccess == null && refused.FileId == 33
            && refused.Report.Contains("Повтор после HTTP 403"));

        var limit = ApiDenial();
        limit.Headers.Add("X-RateLimit-Remaining", "0");
        var challenge = ApiDenial();
        challenge.Headers.Add("cf-mitigated", "challenge");
        var wait = ApiDenial();
        wait.Headers.RetryAfter = new(TimeSpan.FromDays(2));
        var html = new HttpResponseMessage(HttpStatusCode.Gone) { Content = new StringContent("<html>" + Key) };
        foreach (var response in new[] { limit, challenge, wait, html,
            new HttpResponseMessage(HttpStatusCode.NotFound), new HttpResponseMessage(HttpStatusCode.TooManyRequests) })
        {
            var script = new Script((lookup, Json(first)), ("GET " + first, response));
            using var client = new HttpClient(script);
            var issue = await Reject(new PortalCloud(Portal, "77", "Bearer " + Key, client).Download("33", default));
            Require(script.Calls == 2 && issue.Step == PortalStep.Download && issue.Status == response.StatusCode
                && !issue.Report.Contains("Повтор после") && issue.Report.Contains("Сервер портала"));
        }

        using var stop = new CancellationTokenSource();
        var interrupted = new Script((lookup, Json(first)), ("GET " + first, ApiDenial())) { OnDownload = stop.Cancel };
        using var cancelled = new HttpClient(interrupted);
        try { await new PortalCloud(Portal, "77", "Bearer " + Key, cancelled).Download("33", stop.Token); }
        catch (OperationCanceledException) { Require(interrupted.Calls == 2); return; }
        throw new Exception("Cancellation after link refusal should prevent renewal.");
    }

    private static async Task PortalHandlerDownloads()
    {
        const string lookup = "GET file/33/presigneduri";
        const string handler = "/filehandler.ashx";
        const string args = "?action=stream&fileid=33&version=2&stream_auth=tok%2Ben%2Fabc%3D%3D";
        const string signed = Portal + handler + args;
        const string alternate = "/Products/Files/HttpHandlers/filehandler.ashx?authkey=secret%2B%2F=&fileid=33&action=download";
        const string cdn = "https://cdn.example.test" + handler + args;
        static HttpResponseMessage Ok() => new() { Content = new ByteArrayContent([1, 2, 3]) };
        static HttpResponseMessage RedirectTo(string target) => new(HttpStatusCode.Found) { Headers = { Location = new Uri(target) } };

        foreach (var (host, raw) in new[]
        {
            (Portal, signed), (Portal, handler + args), (Portal, alternate),
            (Portal, Portal + ":443" + handler + args), (Portal + ":8443", Portal + ":8443" + handler + args)
        })
        {
            var script = new Script((lookup, Json(raw)), ("KEY GET " + new Uri(new Uri(host), raw).AbsoluteUri, Ok()))
                { ApiPortal = host };
            using var client = new HttpClient(script);
            var storage = new PortalCloud(host, "77", "Bearer " + Key, client);
            Require((await storage.Download("33", default)).SequenceEqual(new byte[] { 1, 2, 3 }) && script.Calls == 2);
        }

        // A normalized path alone must never turn a download into a credentialed request.
        foreach (string raw in new[]
        {
            cdn, Portal + ":8443" + handler + args, "//inventory.example.test" + handler + args,
            Portal + "/other.ashx" + args, Portal + "/files/../filehandler.ashx" + args,
            Portal + "/%66ilehandler.ashx" + args, "/filehandler%2Eashx" + args, Portal + "/foo\\..\\filehandler.ashx" + args,
            signed + "#part", signed + "&extra=secret", signed + "&fileid=33", signed + "&action=stream",
            signed + "&version=2", signed + "&stream_auth=secret", signed + "&FileId=33", signed + "&",
            signed.Replace("fileid=33", "fileid=34"), signed.Replace("fileid=33", "fileid=033"),
            signed.Replace("fileid=33", "fileid=%33%33"), signed.Replace("version=2", "version=-2"),
            signed.Replace("action=stream", "action=other"), signed.Replace("action=stream&", ""),
            signed.Replace("&fileid=33", ""), signed.Replace("fileid", "%66ileid"), signed + ";extra=secret"
        })
        {
            var script = new Script((lookup, Json(raw)), ("GET " + new Uri(new Uri(Portal), raw).AbsoluteUri, Ok()));
            using var client = new HttpClient(script);
            var storage = new PortalCloud(Portal, "77", "Bearer " + Key, client);
            Require((await storage.Download("33", default)).Length == 3 && script.Calls == 2);
        }

        foreach (string raw in new[] { signed.Replace("https://", "http://"), signed.Replace("https://", "https://user@") })
        {
            var script = new Script((lookup, Json(raw)));
            using var client = new HttpClient(script);
            var issue = await Reject(new PortalCloud(Portal, "77", "Bearer " + Key, client).Download("33", default));
            Require(issue.Step == PortalStep.Download && script.Calls == 1);
        }

        using var rejected = new HttpClient(new Script(
            (lookup, Json(signed)), ("KEY GET " + signed, ApiDenial()),
            (lookup, Json(alternate)), ("KEY GET " + Portal + alternate, ApiDenial()),
            (lookup, Json(signed)), ("KEY GET " + signed, RedirectTo(Portal + alternate)),
            ("GET " + Portal + alternate, new HttpResponseMessage(HttpStatusCode.NotFound)),
            (lookup, Json(signed)), ("KEY GET " + signed, RedirectTo(cdn)), ("GET " + cdn, Ok()),
            (lookup, Json(cdn)), ("GET " + cdn, RedirectTo(signed)), ("GET " + signed, Ok()),
            (lookup, Json(signed)), ("KEY GET " + signed, ApiDenial()),
            (lookup, Json(cdn)), ("GET " + cdn, Ok())));
        var storageWithRetry = new PortalCloud(Portal, "77", "Bearer " + Key, rejected);
        var second = await Reject(storageWithRetry.Download("33", default), "новую ссылку");
        Require(second.Status == HttpStatusCode.Forbidden && second.Report.Contains("С ключом портала")
            && second.Report.Contains("Повтор после HTTP 403") && !second.Report.Contains("secret")
            && !second.Report.Contains("stream_auth") && !second.Report.Contains("authkey"));
        var redirected = await Reject(storageWithRetry.Download("33", default));
        Require(redirected.Status == HttpStatusCode.NotFound && redirected.Report.Contains("По временной ссылке")
            && redirected.Report.Contains("Переходов 1") && !redirected.Report.Contains("С ключом портала"));
        for (int i = 0; i < 3; i++) Require((await storageWithRetry.Download("33", default)).Length == 3);
    }

    private static async Task<PortalIssue> Reject(Task result, string? hint = null)
    {
        try { await result; }
        catch (PortalIssue issue)
        {
            Require((hint == null || issue.Message.Contains(hint)) && !issue.ToString().Contains(Key)
                && !issue.Message.Contains("https://") && !issue.Stage.Contains(Key) && !issue.Report.Contains(Key)
                && !issue.Report.Contains(PortalCloud.KeyMark(Key)!) && !issue.Report.Contains("example.test")
                && !issue.Report.Contains("https://"));
            return issue;
        }
        throw new Exception("Invalid DocSpace configuration was accepted.");
    }

    private static HttpResponseMessage ApiDenial() => new(HttpStatusCode.Forbidden)
        { Content = JsonContent.Create(new { error = Key }) };
    private static HttpResponseMessage Root(int id) => Json(new { current = new { id } });
    private static HttpResponseMessage Children(params (int id, string title)[] children) =>
        Json(children.Select(child => new { child.id, child.title }));
    private static HttpResponseMessage Json(object response) => new() { Content = JsonContent.Create(new { response }) };
    private static HttpResponseMessage Redirect() => new(HttpStatusCode.Found) { Headers = { Location = new Uri("/end", UriKind.Relative) } };

    private static void Require(bool ok)
    {
        if (!ok) throw new Exception("DocSpace request or response check failed.");
    }

    private sealed class Failure(Exception exception) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop) =>
            Task.FromException<HttpResponseMessage>(exception);
    }

    private sealed class Script(params (string Expected, HttpResponseMessage Reply)[] steps) : HttpMessageHandler
    {
        private int _index;
        internal int Calls => _index;
        internal string ApiPortal { get; init; } = Portal;
        internal Action? OnDownload { get; init; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            string target = request.RequestUri!.AbsoluteUri;
            string api = ApiPortal + "/api/2.0/files/";
            var step = steps[_index++];
            bool handlerWithKey = step.Expected.StartsWith("KEY ", StringComparison.Ordinal);
            bool apiRequest = target.StartsWith(api, StringComparison.Ordinal);
            if (apiRequest)
            {
                Require(request.Headers.Authorization?.ToString() == "Bearer " + Key);
                target = target[api.Length..];
            }
            else
            {
                Require(!request.Headers.Contains("Cookie"));
                Require(request.Headers.Authorization?.ToString() == (handlerWithKey ? "Bearer " + Key : null));
                OnDownload?.Invoke();
            }
            if (!apiRequest || target.EndsWith("/presigneduri", StringComparison.Ordinal))
                Require(request.Headers.CacheControl is { NoCache: true, NoStore: true });
            if (request.Content is MultipartFormDataContent multipart)
            {
                var file = multipart.Single();
                Require(multipart.Headers.ContentType?.MediaType == "multipart/form-data"
                    && file.Headers.ContentDisposition?.Name?.Trim('"') == "File"
                    && file.Headers.ContentDisposition?.FileName?.Trim('"') == Record
                    && file.Headers.ContentType?.MediaType == "application/octet-stream"
                    && (await file.ReadAsByteArrayAsync(stop)).SequenceEqual(Payload));
            }
            else if (request.Content != null)
            {
                using var body = JsonDocument.Parse(await request.Content.ReadAsStringAsync(stop));
                Require(body.RootElement.EnumerateObject().Count() == 1);
                target += " " + body.RootElement.GetProperty("title").GetString();
            }
            Require($"{request.Method} {target}" == (handlerWithKey ? step.Expected[4..] : step.Expected));
            return step.Reply;
        }
    }
}
