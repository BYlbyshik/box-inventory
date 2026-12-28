package inventory.boxes;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.net.HttpURLConnection;
import java.net.URI;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.UUID;
import java.util.function.Consumer;

import static inventory.boxes.DocSpaceIssue.Step;

final class DocSpace implements DocSpacePath.Folders {
    final URI portal;
    final String authorization;
    final DocSpaceTrace trace = new DocSpaceTrace();
    Consumer<String> progress;
    boolean saved;

    DocSpace(String address, String apiKey) {
        this(CloudStorage.Portal.portalAddress(address), DocSpacePath.authorization(apiKey));
    }

    DocSpace(URI portal, String authorization) {
        this.portal = portal;
        this.authorization = authorization;
        trace.reset();
    }

    void begin(Step next) {
        trace.begin(next);
        if (progress != null) progress.accept(next.label + "…");
    }

    String keyLabel() {
        try {
            byte[] digest = java.security.MessageDigest.getInstance("SHA-256")
                    .digest(("BoxInventory/DocSpace/v1\n" + authorization).getBytes(StandardCharsets.UTF_8));
            String digits = String.format(java.util.Locale.ROOT, "%02X%02X%02X%02X%02X",
                    digest[0], digest[1], digest[2], digest[3], digest[4]);
            return digits.substring(0, 5) + " " + digits.substring(5);
        } catch (java.security.NoSuchAlgorithmException unavailable) {
            return "недоступна";
        }
    }

    String comparison() {
        return portal.getAuthority() + "\nМетка ключа · " + keyLabel();
    }

    DocSpaceIssue issue(Exception error) {
        return DocSpaceIssue.describe(trace, error, comparison());
    }

    DocSpaceReport success(String folder) {
        String title = folder == null ? "Папка пока не найдена" : "Папка доступна для чтения";
        String detail = trace.detail("Ключ принят · HTTP " + trace.code);
        String hint = (folder == null ? "Проверьте путь. Для создания папки нужна запись. " : "")
                + "Проверка не меняет данные. Права на запись не проверялись.";
        return new DocSpaceReport(title, detail, hint, comparison(), true);
    }

    String check(String path) throws Exception {
        trace.reset();
        String id = DocSpacePath.resolve(path, this, false);
        if (id != null) new CloudStorage.Portal(this, id).checkFolder();
        return id;
    }

    @Override public String myDocuments() throws Exception {
        begin(Step.ROOT);
        String id = getJson(portal.resolve("api/2.0/files/@my?count=1"))
                .getJSONObject("response").getJSONObject("current").getString("id");
        trace.passed = Step.ROOT.label;
        return DocSpacePath.numericId(id);
    }

    @Override public List<DocSpacePath.Child> children(String parent) throws Exception {
        begin(Step.SEARCH);
        trace.folder(parent);
        URI endpoint = portal.resolve("api/2.0/files/" + DocSpacePath.numericId(parent) + "/subfolders");
        JSONArray children = getJson(endpoint).getJSONArray("response");
        List<DocSpacePath.Child> folders = new ArrayList<>();
        for (int i = 0; i < children.length(); i++) {
            JSONObject folder = children.getJSONObject(i);
            folders.add(new DocSpacePath.Child(folder.getString("id"), folder.getString("title")));
        }
        trace.passed = "Чтение списка подпапок";
        return folders;
    }

    @Override public String create(String parent, String title) throws Exception {
        begin(Step.CREATE);
        trace.folder(parent);
        URI endpoint = portal.resolve("api/2.0/files/folder/" + DocSpacePath.numericId(parent));
        HttpURLConnection request = connect(endpoint, true);
        try {
            request.setRequestMethod("POST");
            request.setDoOutput(true);
            request.setRequestProperty("Content-Type", "application/json; charset=utf-8");
            byte[] data = new JSONObject().put("title", title).toString().getBytes(StandardCharsets.UTF_8);
            request.setFixedLengthStreamingMode(data.length);
            try (OutputStream output = request.getOutputStream()) { output.write(data); }
            String created = DocSpacePath.numericId(json(request).getJSONObject("response").getString("id"));
            trace.passed = Step.CREATE.label;
            return created;
        } catch (CloudStorage.HttpError failure) {
            if (failure.status != 400 && failure.status != 409) throw failure;
            throw new DocSpacePath.Conflict(failure);
        } finally { request.disconnect(); }
    }

    String upload(File archive, String folder) throws Exception {
        trace.reset();
        String target = DocSpacePath.resolve(folder, this);
        return sendFile(target, archive.getName(), archive, true);
    }

    String sendFile(String target, String name, File data, boolean archive) throws Exception {
        begin(Step.UPLOAD);
        trace.folder(target);
        HttpURLConnection request = connect(portal.resolve("api/2.0/files/" + DocSpacePath.numericId(target) + "/upload"), true);
        try {
            request.setRequestMethod("POST");
            request.setDoOutput(true);
            String boundary = "inventory-" + UUID.randomUUID();
            byte[] header = ("--" + boundary + "\r\nContent-Disposition: form-data; name=\"File\"; filename=\""
                    + name + "\"\r\nContent-Type: application/" + (archive ? "zip" : "octet-stream")
                    + "\r\n\r\n").getBytes(StandardCharsets.UTF_8);
            byte[] ending = ("\r\n--" + boundary + "--\r\n").getBytes(StandardCharsets.UTF_8);
            request.setRequestProperty("Content-Type", "multipart/form-data; boundary=" + boundary);
            request.setFixedLengthStreamingMode(data.length() + header.length + ending.length);
            try (OutputStream output = request.getOutputStream(); InputStream input = new FileInputStream(data)) {
                output.write(header);
                InventoryFiles.transfer(input, output, archive ? InventoryFiles.MAX_ARCHIVE + 1024 * 1024 : SyncJournal.RECORD_LIMIT);
                output.write(ending);
            }
            String result = DocSpacePath.numericId(json(request).getJSONArray("response").getJSONObject(0).getString("id"));
            trace.passed = Step.UPLOAD.label;
            return result;
        } finally {
            request.disconnect();
        }
    }

    Inventory restore(String id, InventoryFiles files) throws Exception {
        trace.reset();
        return download(id, input -> {
            begin(Step.RESTORE);
            return files.restore(input);
        });
    }

    interface Reader<T> { T read(InputStream data) throws Exception; }

    DocSpaceReport checkDownload(String folder, String id) throws Exception {
        trace.reset();
        trace.folder(folder);
        download(id, input -> {
            byte[] sample = new byte[512];
            int count = input.read(sample);
            if (count < 1) throw new IllegalArgumentException();
            trace.detect(new String(sample, 0, count, StandardCharsets.UTF_8));
            if (trace.type.equals("HTML")) throw new IllegalArgumentException();
            return true;
        });
        return new DocSpaceReport("Файл доступен для скачивания",
                trace.detail("Ссылка получена · HTTP " + trace.code),
                "Проверено начало файла. Данные не сохранены. Сравните ID файла на обоих устройствах.",
                comparison(), true);
    }

    <T> T download(String id, Reader<T> reader) throws Exception {
        trace.file = DocSpacePath.numericId(id);
        trace.previousStatus = 0;
        try {
            return downloadOnce(id, reader);
        } catch (CloudStorage.HttpError failure) {
            // Only a refusal of the signed URL can benefit from renewal. Never replay a reader.
            int status = failure.status;
            if (trace.step != Step.DOWNLOAD || trace.code != status ||
                    (status != 401 && status != 403 && status != 410) ||
                    trace.limit || trace.challenge || trace.retrySeconds > 0 || trace.type.equals("HTML")
                    || Thread.currentThread().isInterrupted()) throw failure;
            trace.previousStatus = status;
            return downloadOnce(id, reader);
        }
    }

    private boolean samePortal(URI address) {
        return "https".equalsIgnoreCase(address.getScheme()) && address.getRawUserInfo() == null
                && portal.getHost().equalsIgnoreCase(address.getHost())
                && (portal.getPort() < 0 ? 443 : portal.getPort()) == (address.getPort() < 0 ? 443 : address.getPort());
    }

    // Some portals require a Bearer header even on their own presigned stream. Treat every
    // returned URL as untrusted. Only the exact handler for the requested ID can use the key.
    private boolean portalFileHandler(URI link, URI address, String id) {
        if (!samePortal(address) || link.getRawFragment() != null || link.getRawQuery() == null) return false;
        if (link.getRawAuthority() != null && !link.isAbsolute()) return false;
        String path = link.getRawPath();
        if (!"/filehandler.ashx".equals(path)
                && !"/Products/Files/HttpHandlers/filehandler.ashx".equals(path)) return false;
        if (!path.equals(address.getRawPath())) return false;
        Set<String> seen = new HashSet<>();
        for (String part : link.getRawQuery().split("&", -1)) {
            int split = part.indexOf('=');
            if (split < 1 || split == part.length() - 1 || part.indexOf(';') >= 0 || part.indexOf('?') >= 0) return false;
            String name = part.substring(0, split);
            String value = part.substring(split + 1);
            if (!seen.add(name)) return false;
            switch (name) {
                case "fileid":
                    if (!value.equals(id)) return false;
                    break;
                case "action":
                    if (!value.equals("stream") && !value.equals("download")) return false;
                    break;
                case "version":
                    if (!value.matches("[0-9]+")) return false;
                    break;
                case "stream_auth":
                case "authkey":
                    break;
                default: return false;
            }
        }
        return seen.contains("fileid") && seen.contains("action");
    }

    private <T> T downloadOnce(String id, Reader<T> reader) throws Exception {
        begin(Step.LINK);
        HttpURLConnection lookup = connect(portal.resolve("api/2.0/files/file/" + DocSpacePath.numericId(id) + "/presigneduri"), true);
        URI source;
        boolean portalHandler;
        try {
            Object link = json(lookup).get("response");
            if (!(link instanceof String) || ((String) link).trim().isEmpty()) throw new IllegalArgumentException();
            URI returned = URI.create((String) link);
            source = portal.resolve(returned);
            portalHandler = portalFileHandler(returned, source, id);
            if (portalHandler) {
                // Use the configured authority, never the one supplied in a response.
                source = portal.resolve(returned.getRawPath() + "?" + returned.getRawQuery());
            }
        } finally {
            lookup.disconnect();
        }
        trace.passed = Step.LINK.label;
        begin(Step.DOWNLOAD);
        for (int attempt = 0; attempt < 5; attempt++) {
            if (!"https".equalsIgnoreCase(source.getScheme()) || source.getHost() == null || source.getUserInfo() != null) {
                throw new IllegalArgumentException();
            }
            trace.begin(Step.DOWNLOAD);
            trace.external = !samePortal(source);
            trace.redirects = attempt;
            boolean authorize = attempt == 0 && portalHandler && !trace.external;
            HttpURLConnection download = connect(source, authorize);
            try {
                trace.portalAuth = authorize;
                int status = download.getResponseCode();
                trace.response(download, status);
                if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308) {
                    String location = download.getHeaderField("Location");
                    if (location == null || attempt == 4) throw new CloudStorage.HttpError(status);
                    source = source.resolve(location);
                    continue;
                }
                CloudStorage.check(status);
                String type = download.getContentType();
                if (type != null && type.split(";", 2)[0].trim().equalsIgnoreCase("text/html")) {
                    throw new IllegalArgumentException();
                }
                try (InputStream input = download.getInputStream()) {
                    T result = reader.read(input);
                    trace.passed = Step.DOWNLOAD.label;
                    return result;
                }
            } finally {
                download.disconnect();
            }
        }
        throw new IOException("Слишком много перенаправлений DocSpace");
    }

    private HttpURLConnection connect(URI url, boolean authenticated) throws IOException {
        HttpURLConnection connection = (HttpURLConnection) url.toURL().openConnection();
        connection.setInstanceFollowRedirects(false);
        connection.setUseCaches(false);
        connection.setRequestProperty("User-Agent", "BoxInventory/Android");
        if (trace.step == Step.DOWNLOAD || trace.step == Step.LINK)
            connection.setRequestProperty("Cache-Control", "no-cache, no-store");
        connection.setConnectTimeout(15_000);
        connection.setReadTimeout(35_000);
        if (authenticated) {
            connection.setRequestProperty("Authorization", authorization);
            if (trace.step != Step.DOWNLOAD) connection.setRequestProperty("Accept", "application/json");
        }
        return connection;
    }

    JSONObject getJson(URI endpoint) throws Exception {
        HttpURLConnection request = connect(endpoint, true);
        try { return json(request); }
        finally { request.disconnect(); }
    }

    private JSONObject json(HttpURLConnection connection) throws Exception {
        int status = connection.getResponseCode();
        trace.response(connection, status);
        CloudStorage.check(status);
        ByteArrayOutputStream output = new ByteArrayOutputStream();
        try (InputStream data = connection.getInputStream()) {
            InventoryFiles.transfer(data, output, 5 * 1024 * 1024);
        }
        String body = output.toString("UTF-8");
        trace.detect(body);
        return new JSONObject(body);
    }

}
