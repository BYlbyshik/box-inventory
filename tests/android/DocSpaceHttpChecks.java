package inventory.boxes;

import org.json.JSONObject;

import java.io.ByteArrayInputStream;
import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.SocketTimeoutException;
import java.net.URL;
import java.net.URLConnection;
import java.net.URLStreamHandler;
import java.net.UnknownHostException;
import java.nio.charset.StandardCharsets;
import java.util.ArrayDeque;
import java.util.Arrays;
import java.util.Deque;
import java.util.Locale;
import javax.net.ssl.SSLException;

import static inventory.boxes.DocSpaceIssue.Step.*;

/** Run in a separate Android app_process. HTTPS is intercepted in this process only. */
public final class DocSpaceHttpChecks {
    private static final String HOST = "https://portal.example.test";
    private static final String FILES = HOST + "/api/2.0/files/";
    private static final String SIGNED = "https://cdn.example.test/content?signature=temporary-secret";
    private static final String REISSUED = "https://cdn.example.test/content?signature=renewed-secret";
    private static final String SAME_ORIGIN = HOST + "/download?signature=portal-secret";
    private static final String ID = "8e2d14c9-5bb3-424c-9898-7f6d99114023";
    private static final String PATH = "Склад-PrivateFolder/Коробки";
    private static final String LABEL = "8F3E5 C363B";
    private static final String HTML = "<html>private-response</html>";
    private static final String DENIED = "{\"error\":{\"message\":\"private-response Bearer demo-only\"}}";
    private static final String LISTING = "{\"current\":{\"id\":44},\"files\":[{\"id\":30,\"title\":\""
            + SyncJournal.filename(ID) + "\"}],\"folders\":[],\"total\":1}";
    private static final Deque<Reply> replies = new ArrayDeque<>();

    private static void check(boolean ok, String message) {
        if (!ok) throw new AssertionError(message);
    }

    private static final class Reply {
        final String method, url, body;
        final int status;
        final boolean signed;
        boolean portalHandler;
        String remaining, retryAfter, mitigation, location;
        int bytesRead;

        Reply(String method, String path, int status, String body) {
            this.method = method;
            signed = path.startsWith("https://");
            this.url = signed ? path : FILES + path;
            this.status = status;
            this.body = body;
        }
    }

    private static Reply expect(String method, String path, int status, String body) {
        Reply reply = new Reply(method, path, status, body);
        replies.add(reply);
        return reply;
    }

    private static void get(String path, String response) {
        expect("GET", path, 200, "{\"response\":" + response + "}");
    }

    private static void folders(boolean exists) {
        get("@my", "{\"current\":{\"id\":12}}");
        get("12/subfolders", "[{\"id\":26,\"title\":\"Склад-PrivateFolder\"}]");
        get("26/subfolders", exists ? "[{\"id\":44,\"title\":\"Коробки\"}]" : "[]");
    }

    private static final class Stub extends HttpURLConnection {
        final ByteArrayOutputStream sent = new ByteArrayOutputStream();
        final Reply reply;

        Stub(URL url) {
            super(url);
            reply = replies.poll();
            check(reply != null, "Unexpected request");
            String actual = url.toString();
            check(actual.equals(reply.url) || (!reply.signed && actual.startsWith(reply.url + "?")),
                    "Wrong endpoint, expected " + reply.url);
            check(!actual.contains("demo-only"), "API key in URL");
        }

        @Override public void disconnect() {}
        @Override public String getContentType() {
            if (reply.body.equals(HTML)) return "text/html; charset=utf-8";
            if (reply.body.startsWith("{")) return "application/json; charset=utf-8";
            return reply.signed ? "application/octet-stream" : "text/plain";
        }
        @Override public String getHeaderField(String name) {
            if ("Location".equalsIgnoreCase(name)) return reply.location;
            if ("Content-Type".equalsIgnoreCase(name)) return getContentType();
            if ("X-RateLimit-Remaining".equalsIgnoreCase(name)) return reply.remaining;
            if ("cf-mitigated".equalsIgnoreCase(name)) return reply.mitigation;
            if ("Retry-After".equalsIgnoreCase(name)) return reply.retryAfter;
            return null;
        }
        @Override public InputStream getErrorStream() {
            return reply.status >= 400 ? new ByteArrayInputStream(reply.body.getBytes(StandardCharsets.UTF_8)) : null;
        }
        @Override public void connect() {}
        @Override public boolean usingProxy() { return false; }
        @Override public OutputStream getOutputStream() { return sent; }

        @Override public int getResponseCode() throws IOException {
            check(reply.method.equals(getRequestMethod()), "Wrong HTTP method");
            check(!getInstanceFollowRedirects(), "Automatic redirect enabled");
            String auth = getRequestProperty("Authorization");
            if (reply.signed || reply.url.endsWith("/presigneduri"))
                check(!getUseCaches(), "Signed link or file request still permits cached responses");
            if (reply.signed && !reply.portalHandler) {
                check(auth == null, "API key forwarded to file server");
            } else {
                check("Bearer demo-only".equals(auth), "Missing or malformed Bearer header");
            }
            if (reply.url.endsWith("/upload")) {
                check(getRequestProperty("Content-Type").startsWith("multipart/form-data;"), "Wrong upload type");
                check(sent.toString("UTF-8").contains("DEMO-BYTES"), "Missing file data");
            } else if (reply.url.endsWith("/folder/26")) {
                try {
                    check("Коробки".equals(new JSONObject(sent.toString("UTF-8")).getString("title")),
                            "Wrong folder name");
                } catch (org.json.JSONException invalid) { throw new AssertionError(invalid); }
            } else {
                check(sent.size() == 0, "Read request with body");
            }
            return reply.status;
        }

        @Override public InputStream getInputStream() {
            check(reply.status < 400, "Use error stream for refused requests");
            return new ByteArrayInputStream(reply.body.getBytes(StandardCharsets.UTF_8)) {
                @Override public int read() {
                    int value = super.read();
                    if (value >= 0) reply.bytesRead++;
                    return value;
                }

                @Override public int read(byte[] buffer, int offset, int length) {
                    int count = super.read(buffer, offset, length);
                    if (count > 0) reply.bytesRead += count;
                    return count;
                }
            };
        }
    }

    private interface Request { void run() throws Exception; }

    private static String safeReport(String report) {
        String text = report.toLowerCase(Locale.ROOT);
        check(text.contains("1.9.0") && text.contains("android") && text.contains("wi-fi"), "Missing client details");
        for (String secret : new String[]{"demo-only", "temporary-secret", "private-response", "example.test",
                "privatefolder", "https://", "renewed-secret", "portal-secret", "stream-secret", "handler-secret", ID, "8f3e5 c363b", "8f3e5c363b"}) {
            check(!text.contains(secret), "Report exposed private data");
        }
        return text;
    }

    private static String failure(DocSpace client, DocSpaceIssue.Step step, int expected, boolean needsKey,
                                  Request request) {
        return failure(client, step, expected, needsKey, request, false);
    }

    private static String failure(DocSpace client, DocSpaceIssue.Step step, int expected, boolean needsKey,
                                  Request request, boolean retried) {
        try {
            request.run();
        } catch (Exception error) {
            check(replies.isEmpty(), "Request failed before reaching the intended endpoint");
            DocSpaceIssue issue = client.issue(error);
            check(issue.step == step, "Wrong stage, expected " + step + ", got " + issue.step);
            check(issue.status == expected, "Wrong HTTP status");
            check(issue.needsKey() == needsKey, "Wrong advice about the API key");
            check(!issue.title.isEmpty() && !issue.detail.isEmpty() && !issue.hint.isEmpty(), "Missing explanation");
            String text = (issue.title + " " + issue.detail + " " + issue.hint).toLowerCase(Locale.ROOT);
            check(!text.contains("demo-only") && !text.contains("temporary-secret")
                    && !text.contains("renewed-secret") && !text.contains("portal-secret")
                    && !text.contains("stream-secret") && !text.contains("handler-secret")
                    && !text.contains("private-response"), "Unsafe data in error message");
            if (retried) {
                String detail = issue.detail.toLowerCase(Locale.ROOT);
                check(detail.contains("повтор") && detail.contains("файл · id 30"),
                        "Second failure missing retry or file ID in details");
            }
            String report = safeReport(issue.report("1.9.0", 37, "Wi-Fi"));
            check(report.contains("http " + expected), "Missing report status");
            if (step == LIST) check(report.contains("id 44"), "Missing target folder ID");
            return text + "\n" + report;
        }
        throw new AssertionError("Expected failure for HTTP " + expected);
    }

    private static void forbiddenChecks() throws Exception {
        DocSpace client = new DocSpace(HOST, "demo-only");
        expect("GET", "44", 403, DENIED);
        String api = failure(client, LIST, 403, false, () -> client.check("44"));
        check(api.contains("json") && api.contains("чтение папки"), "Missing API response details");

        expect("GET", "44", 403, HTML);
        String html = failure(client, LIST, 403, false, () -> client.check("44"));
        check(html.contains("html") && !html.contains("нет прав"), "HTML misreported as missing permission");

        expect("GET", "44", 403, "unknown private-response " + SIGNED);
        String unknown = failure(client, LIST, 403, false, () -> client.check("44"));
        check(!unknown.contains("нет прав") && !unknown.contains("лимит"), "Unsupported diagnosis");

        Reply limited = expect("GET", "44", 403, DENIED);
        limited.remaining = "0";
        limited.retryAfter = "120";
        String limit = failure(client, LIST, 403, false, () -> client.check("44"));
        check(limit.contains("лимит") && limit.contains("2 мин."), "Rate limit or delay missing");
        check(DocSpaceTrace.retryDelay("Thu, 01 Jan 1970 00:01:00 GMT", 12) == 48
                && DocSpaceTrace.retryDelay("Thu, 01 Jan 1970 00:01:00 GMT", 61) == 0
                && DocSpaceTrace.retryDelay("invalid", 0) == 0, "Incorrect HTTP-date parsing");

        expect("GET", "44", 403, HTML).mitigation = "challenge";
        String browser = failure(client, LIST, 403, false, () -> client.check("44"));
        check(browser.contains("браузере") && !browser.contains("лимит"), "Missed browser challenge");
        expect("GET", "44", 403, "  <!doctype html>" + SIGNED);
        String proxy = failure(client, LIST, 403, false, () -> client.check("44"));
        check(proxy.contains("html") && !proxy.contains("браузере"), "Stale challenge or missed HTML preview");

        expect("GET", "44", 200, HTML);
        String login = failure(client, LIST, 200, false, () -> client.check("44"));
        check(login.contains("html"), "HTML login page not identified");
        System.out.println("OK  Android 403 API, HTML, unknown and rate-limited responses");
    }

    private static void link(String url) {
        get("file/30/presigneduri", JSONObject.quote(url));
    }

    private static Reply handler(String url, int status, String body) {
        Reply reply = expect("GET", url, status, body);
        reply.portalHandler = true;
        return reply;
    }

    private static void handlerChecks() throws Exception {
        DocSpace client = new DocSpace(HOST, "demo-only");
        CloudStorage.Portal cloud = new CloudStorage.Portal(client, "44");
        byte[] expected = "DEMO-BYTES".getBytes(StandardCharsets.UTF_8);
        String path = "/filehandler.ashx";
        String query = "?action=stream&fileid=30&version=2&stream_auth=stream-secret%2B%2F%3D";
        String stream = HOST + path + query;
        String download = HOST + "/Products/Files/HttpHandlers/filehandler.ashx?fileid=30&action=download&authkey=handler-secret";

        for (String url : new String[]{stream, download, HOST + ":443" + path + "?action=stream&fileid=30", path + query}) {
            link(url);
            handler(url.startsWith("/") ? HOST + url : url.replace(HOST + ":443/", HOST + "/"), 200, "DEMO-BYTES");
            check(Arrays.equals(cloud.download("30"), expected) && replies.isEmpty(), "Portal handler not read");
        }

        link(stream);
        handler(stream, 200, "DEMO-BYTES");
        DocSpaceReport result = client.checkDownload("44", "30");
        check(result.success && replies.isEmpty() && result.detail.contains("С ключом портала"),
                "Portal handler probe failed or missing access method");
        safeReport(result.report("1.9.0", 37, "Wi-Fi"));
        link(download);
        handler(download, 403, HTML);
        failure(client, DOWNLOAD, 403, false, () -> client.checkDownload("44", "30"));

        // The target may be a valid portal handler itself. A redirect never grants it the key.
        for (String target : new String[]{SIGNED, download}) {
            link(stream);
            handler(stream, 302, "").location = target;
            expect("GET", target, 200, "DEMO-BYTES");
            check(Arrays.equals(cloud.download("30"), expected) && replies.isEmpty(), "Handler redirect failed");
        }
        link(SIGNED);
        expect("GET", SIGNED, 307, "").location = stream;
        expect("GET", stream, 200, "DEMO-BYTES");
        check(Arrays.equals(cloud.download("30"), expected) && replies.isEmpty(), "CDN redirect failed");

        // Unrecognized URLs may be rejected before the request or opened anonymously. The stub
        // checks the header independently of the client and fails with AssertionError on a leak.
        for (String url : new String[]{
                HOST + ":8443" + path + query, HOST + ".other.test" + path + query,
                "https://cdn.example.test" + path + query, "https://user@portal.example.test" + path + query,
                HOST + "/other" + path + query, HOST + path + "/extra" + query,
                HOST + "/%66ilehandler.ashx" + query, HOST + "/%5Cfilehandler.ashx" + query,
                HOST + "/\\filehandler.ashx" + query, stream + "#fragment",
                HOST + path + "?action=stream", HOST + path + "?fileid=30",
                stream.replace("stream&", "preview&"), stream.replace("fileid=30", "fileid=31"),
                stream.replace("fileid=30", "fileid=030"), stream.replace("version=2", "version=2a"),
                stream + "&fileid=30", stream + "&action=download", stream + "&version=2",
                stream + "&stream_auth=again", download + "&authkey=again", stream + "&extra=1",
                stream + ";action=download", stream + "?fileid=31", stream + "&FileId=30"}) {
            link(url);
            Reply anonymous = expect("GET", url, 200, "DEMO-BYTES");
            try {
                cloud.download("30");
            } catch (IllegalArgumentException | IOException rejected) {
                if (replies.peek() == anonymous) replies.removeFirst();
            }
            check(replies.isEmpty(), "Unexpected portal handler response sequence");
        }
        System.out.println("OK  Android portal handler authorization, strict origin, route, parameters and redirects");
    }

    private static void signedDownloadChecks() throws Exception {
        DocSpace client = new DocSpace(HOST, "demo-only");
        CloudStorage.Portal cloud = new CloudStorage.Portal(client, "44");
        byte[] expected = "DEMO-BYTES".getBytes(StandardCharsets.UTF_8);
        for (int status : new int[]{401, 403, 410}) {
            link(SIGNED);
            expect("GET", SIGNED, status, DENIED);
            link(REISSUED);
            expect("GET", REISSUED, 200, "DEMO-BYTES");
            check(Arrays.equals(cloud.download("30"), expected) && replies.isEmpty(), "Fresh link not used");

            link(SIGNED);
            expect("GET", SIGNED, status, "private-response");
            link(REISSUED);
            expect("GET", REISSUED, status, DENIED);
            failure(client, DOWNLOAD, status, false, () -> cloud.download("30"), true);
        }

        // Other signed targets on the portal, before or after a redirect, get no API key.
        link(SIGNED);
        expect("GET", SIGNED, 302, "").location = SAME_ORIGIN;
        expect("GET", SAME_ORIGIN, 403, DENIED);
        link(SAME_ORIGIN);
        expect("GET", SAME_ORIGIN, 307, "").location = REISSUED;
        expect("GET", REISSUED, 200, "DEMO-BYTES");
        check(Arrays.equals(cloud.download("30"), expected) && replies.isEmpty(), "Redirected retry failed");

        link(SIGNED);
        for (int i = 0; i < 5; i++) expect("GET", SIGNED, 302, "").location = SIGNED;
        failure(client, DOWNLOAD, 302, false, () -> cloud.download("30"));

        for (int status : new int[]{401, 403, 404, 410}) {
            expect("GET", "file/30/presigneduri", status, DENIED);
            failure(client, LINK, status, status == 401, () -> cloud.download("30"));
        }
        link(SIGNED);
        expect("GET", SIGNED, 403, DENIED);
        expect("GET", "file/30/presigneduri", 401, DENIED);
        failure(client, LINK, 401, true, () -> cloud.download("30"));

        for (int status : new int[]{404, 429, 503}) {
            link(SIGNED);
            expect("GET", SIGNED, status, DENIED);
            failure(client, DOWNLOAD, status, false, () -> cloud.download("30"));
        }
        for (int status : new int[]{401, 403, 410, 200}) {
            link(SIGNED);
            expect("GET", SIGNED, status, HTML);
            failure(client, DOWNLOAD, status, false, () -> cloud.download("30"));
        }
        for (int status : new int[]{401, 403, 410}) {
            for (int signal = 0; signal < 4; signal++) {
                link(SIGNED);
                Reply refusal = expect("GET", SIGNED, status, signal == 3 ? "  <!doctype html>" + SIGNED : DENIED);
                if (signal == 0) refusal.remaining = "0";
                if (signal == 1) refusal.retryAfter = "120";
                if (signal == 2) refusal.mitigation = "challenge";
                failure(client, DOWNLOAD, status, false, () -> cloud.download("30"));
            }
        }

        // Real file handlers can return only the status, with no error body to classify.
        link(SIGNED);
        expect("GET", SIGNED, 403, "");
        link(REISSUED);
        expect("GET", REISSUED, 200, "DEMO-BYTES");
        DocSpaceReport renewed = client.checkDownload("44", "30");
        check(renewed.success && replies.isEmpty(), "A bodyless file refusal did not renew the link");
        String recovered = safeReport(renewed.report("1.9.0", 37, "Wi-Fi"));
        check(recovered.contains("id 30") && recovered.contains("id 44") && recovered.contains("http 200"),
                "Recovery report lost the final status or IDs");

        link(SIGNED);
        expect("GET", SIGNED, 403, DENIED);
        link(REISSUED);
        expect("GET", REISSUED, 403, DENIED);
        String failed = failure(client, DOWNLOAD, 403, false, () -> client.checkDownload("44", "30"), true);
        check(failed.contains("id 44"), "Diagnostic lost folder ID");

        // A probe never opens the folder, restores a backup, or reads the whole journal file.
        link(SIGNED);
        byte[] large = new byte[256 * 1024];
        Arrays.fill(large, (byte) 'x');
        Reply sample = expect("GET", SIGNED, 200, "private-response" + new String(large, StandardCharsets.UTF_8));
        DocSpaceReport result = client.checkDownload("44", "30");
        check(result.success && replies.isEmpty() && sample.bytesRead > 0 && sample.bytesRead <= 64 * 1024,
                "Diagnostic read was empty or unbounded");
        String report = safeReport(result.report("1.9.0", 37, "Wi-Fi"));
        check(report.contains("id 44") && report.contains("id 30") && !result.detail.toLowerCase(Locale.ROOT).contains("повтор"),
                "Diagnostic lost IDs or retained the previous retry");
        System.out.println("OK  Signed URL renewal, redirects, refusal limits, isolated credentials and bounded file checks");
    }

    public static void main(String[] args) throws Exception {
        URL.setURLStreamHandlerFactory(protocol -> {
            // New Android releases also look up local JAR resources while initializing UUID.
            if ("jar".equals(protocol) || "file".equals(protocol)) return null;
            check("https".equals(protocol), "Unexpected protocol");
            return new URLStreamHandler() {
                @Override protected URLConnection openConnection(URL url) { return new Stub(url); }
            };
        });
        for (String invalid : new String[]{"http://portal.example.test", HOST + "/login", HOST + "?token=1",
                "https://user@portal.example.test"}) {
            try {
                new DocSpace(invalid, "demo-only");
                throw new AssertionError("Invalid portal accepted");
            } catch (IllegalArgumentException expected) { }
        }
        DocSpace client = new DocSpace(HOST + "/", "Bearer demo-only");
        check(LABEL.equals(client.keyLabel()) && LABEL.equals(new DocSpace(HOST, " demo-only ").keyLabel()),
                "Key label must match across devices and Bearer input formats");
        check(!LABEL.equals(new DocSpace(HOST, "other-demo-key").keyLabel()), "Distinct test keys share a label");
        folders(false);
        check(client.check(PATH) == null && replies.isEmpty(), "Missing folder probe should be read-only");
        safeReport(client.success(null).report("1.9.0", 37, "Wi-Fi"));
        get("44", LISTING);
        check("44".equals(client.check("44")) && replies.isEmpty(), "Direct folder ID must be verified");
        folders(true);
        get("44", LISTING);
        check("44".equals(client.check(PATH)) && replies.isEmpty(), "Existing folder not verified");
        String success = safeReport(client.success("44").report("1.9.0", 37, "Wi-Fi"));
        check(success.contains("id 44") && client.success("44").comparison.contains(LABEL),
                "Missing folder ID or local key comparison");
        System.out.println("OK  Android portal validation, key labels and read-only checks");

        String secret = "demo-only";
        String previous = "";
        for (IOException network : new IOException[]{new UnknownHostException(secret), new SSLException(secret),
                new SocketTimeoutException(secret)}) {
            DocSpaceIssue issue = DocSpaceIssue.describe(ROOT, network);
            check(issue.status == 0 && !issue.needsKey(), "Network error mistaken for API response");
            check(!issue.title.equals(previous) && !(issue.title + issue.detail + issue.hint).contains(secret),
                    "Unsafe or indistinct network error");
            safeReport(issue.report("1.9.0", 37, "Wi-Fi"));
            previous = issue.title;
        }
        expect("GET", "@my", 401, HTML);
        check(failure(client, ROOT, 401, true, () -> client.check(PATH)).contains("ключ"), "Missing key guidance");
        expect("GET", "@my", 404, HTML);
        check(failure(client, ROOT, 404, false, () -> client.check(PATH)).contains("id"), "Missing guest guidance");
        forbiddenChecks();
        expect("GET", "44", 404, HTML);
        check(failure(client, LIST, 404, false, () -> client.check("44")).contains("не найдена"), "Missing folder guidance");
        for (int status : new int[]{302, 408, 429, 502, 503, 504}) {
            expect("GET", "44", status, HTML);
            failure(client, LIST, status, false, () -> client.check("44"));
        }
        get("44", LISTING.replace("\"id\":44", "\"id\":99"));
        failure(client, LIST, 200, false, () -> client.check("44"));
        System.out.println("OK  API key, folder access, rate limit, gateway, HTML and mismatched ID errors");

        for (int status : new int[]{403, 409}) {
            folders(false);
            expect("POST", "folder/26", status, HTML);
            if (status == 409) get("26/subfolders", "[]");
            failure(client, CREATE, status, false, () -> DocSpacePath.resolve(PATH, client));
        }
        folders(false);
        expect("POST", "folder/26", 200, "{\"response\":{\"id\":44}}");
        get("26/subfolders", "[{\"id\":44,\"title\":\"Коробки\"}]");
        String folder = DocSpacePath.resolve(PATH, client);
        check("44".equals(folder), "Folder creation failed");
        CloudStorage.Portal cloud = new CloudStorage.Portal(client, folder);
        get("44", LISTING);
        check("30".equals(cloud.list().get(ID)), "Missing journal entry");
        signedDownloadChecks();
        handlerChecks();
        link(SIGNED);
        expect("GET", SIGNED, 200, "DEMO-BYTES");
        check(Arrays.equals(cloud.download("30"), "DEMO-BYTES".getBytes(StandardCharsets.UTF_8)), "Bad download");
        System.out.println("OK  Folder creation, journal listing and isolated signed link credentials");

        File data = new File(args[0]);
        get("44", LISTING);
        cloud.list();
        expect("POST", "44/upload", 403, DENIED);
        String refused = failure(client, UPLOAD, 403, false, () -> cloud.upload(SyncJournal.filename(ID), data));
        check(refused.contains("успешно · чтение папки"), "Lost successful read before write refusal");
        expect("GET", "44", 403, DENIED);
        String fresh = failure(client, LIST, 403, false, () -> client.check("44"));
        check(!fresh.contains("успешно · чтение папки"), "Stale progress leaked into a new probe");
        for (int status : new int[]{403, 413, 507, 200}) {
            expect("POST", "44/upload", status, HTML);
            failure(client, UPLOAD, status, false, () -> cloud.upload(SyncJournal.filename(ID), data));
        }
        String uploaded = "{\"response\":[{\"id\":42}]}";
        expect("POST", "44/upload", 200, uploaded);
        cloud.upload(SyncJournal.filename(ID), data);
        folders(true);
        expect("POST", "44/upload", 200, uploaded);
        check(client.upload(data, PATH).equals("42") && replies.isEmpty(), "Bad archive upload");
        System.out.println("OK  Journal and archive uploads, refused writes and HTML masquerading as success");
    }
}
