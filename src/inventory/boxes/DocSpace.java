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
import java.util.List;
import java.util.UUID;
import java.util.function.Consumer;

import static inventory.boxes.DocSpaceIssue.Step;

final class DocSpace implements DocSpacePath.Folders {
    final URI portal;
    final String authorization;
    private Step step = Step.ROOT;
    private int responseCode;
    Consumer<String> progress;
    boolean saved;

    DocSpace(String address, String apiKey) {
        this(CloudStorage.Portal.portalAddress(address), DocSpacePath.authorization(apiKey));
    }

    DocSpace(URI portal, String authorization) {
        this.portal = portal;
        this.authorization = authorization;
    }

    void begin(Step next) {
        step = next;
        responseCode = 0;
        if (progress != null) progress.accept(next.label + "…");
    }

    DocSpaceIssue issue(Exception error) { return DocSpaceIssue.describe(step, error, responseCode); }

    String check(String path) throws Exception {
        String id = DocSpacePath.resolve(path, this, false);
        if (id != null) new CloudStorage.Portal(this, id).checkFolder();
        return id;
    }

    @Override public String myDocuments() throws Exception {
        begin(Step.ROOT);
        return getJson(portal.resolve("api/2.0/files/@my?count=1"))
                .getJSONObject("response").getJSONObject("current").getString("id");
    }

    @Override public List<DocSpacePath.Child> children(String parent) throws Exception {
        begin(Step.SEARCH);
        URI endpoint = portal.resolve("api/2.0/files/" + DocSpacePath.numericId(parent) + "/subfolders");
        JSONArray children = getJson(endpoint).getJSONArray("response");
        List<DocSpacePath.Child> folders = new ArrayList<>();
        for (int i = 0; i < children.length(); i++) {
            JSONObject folder = children.getJSONObject(i);
            folders.add(new DocSpacePath.Child(folder.getString("id"), folder.getString("title")));
        }
        return folders;
    }

    @Override public String create(String parent, String title) throws Exception {
        begin(Step.CREATE);
        URI endpoint = portal.resolve("api/2.0/files/folder/" + DocSpacePath.numericId(parent));
        HttpURLConnection request = connect(endpoint, true);
        try {
            request.setRequestMethod("POST");
            request.setDoOutput(true);
            request.setRequestProperty("Content-Type", "application/json; charset=utf-8");
            byte[] data = new JSONObject().put("title", title).toString().getBytes(StandardCharsets.UTF_8);
            request.setFixedLengthStreamingMode(data.length);
            try (OutputStream output = request.getOutputStream()) { output.write(data); }
            return json(request).getJSONObject("response").getString("id");
        } catch (CloudStorage.HttpError failure) {
            if (failure.status != 400 && failure.status != 409) throw failure;
            throw new DocSpacePath.Conflict(failure);
        } finally { request.disconnect(); }
    }

    String upload(File archive, String folder) throws Exception {
        String target = DocSpacePath.resolve(folder, this);
        return sendFile(target, archive.getName(), archive, true);
    }

    String sendFile(String target, String name, File data, boolean archive) throws Exception {
        begin(Step.UPLOAD);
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
            return DocSpacePath.numericId(json(request).getJSONArray("response").getJSONObject(0).getString("id"));
        } finally {
            request.disconnect();
        }
    }

    Inventory restore(String id, InventoryFiles files) throws Exception {
        return download(id, input -> {
            begin(Step.RESTORE);
            return files.restore(input);
        });
    }

    interface Reader<T> { T read(InputStream data) throws Exception; }

    <T> T download(String id, Reader<T> reader) throws Exception {
        begin(Step.LINK);
        HttpURLConnection lookup = connect(portal.resolve("api/2.0/files/file/" + DocSpacePath.numericId(id) + "/presigneduri"), true);
        URI source;
        try {
            Object link = json(lookup).get("response");
            if (!(link instanceof String) || ((String) link).trim().isEmpty()) throw new IllegalArgumentException();
            source = portal.resolve((String) link);
        } finally {
            lookup.disconnect();
        }
        begin(Step.DOWNLOAD);
        for (int attempt = 0; attempt < 5; attempt++) {
            if (!"https".equalsIgnoreCase(source.getScheme()) || source.getHost() == null || source.getUserInfo() != null) {
                throw new IllegalArgumentException();
            }
            HttpURLConnection download = connect(source, false);
            try {
                responseCode = 0;
                int status = responseCode = download.getResponseCode();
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
                try (InputStream input = download.getInputStream()) { return reader.read(input); }
            } finally {
                download.disconnect();
            }
        }
        throw new IOException("Слишком много перенаправлений DocSpace");
    }

    private HttpURLConnection connect(URI url, boolean authenticated) throws IOException {
        HttpURLConnection connection = (HttpURLConnection) url.toURL().openConnection();
        connection.setInstanceFollowRedirects(false);
        connection.setConnectTimeout(15_000);
        connection.setReadTimeout(35_000);
        if (authenticated) {
            connection.setRequestProperty("Authorization", authorization);
            connection.setRequestProperty("Accept", "application/json");
        }
        return connection;
    }

    JSONObject getJson(URI endpoint) throws Exception {
        HttpURLConnection request = connect(endpoint, true);
        try { return json(request); }
        finally { request.disconnect(); }
    }

    private JSONObject json(HttpURLConnection connection) throws Exception {
        responseCode = connection.getResponseCode();
        CloudStorage.check(responseCode);
        ByteArrayOutputStream output = new ByteArrayOutputStream();
        try (InputStream data = connection.getInputStream()) {
            InventoryFiles.transfer(data, output, 5 * 1024 * 1024);
        }
        return new JSONObject(output.toString("UTF-8"));
    }

}
