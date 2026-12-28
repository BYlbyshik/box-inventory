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

final class DocSpace implements DocSpacePath.Folders {
    final URI portal;
    final String authorization;

    DocSpace(String address, String apiKey) {
        portal = CloudStorage.Portal.portalAddress(address);
        authorization = DocSpacePath.authorization(apiKey);
    }

    @Override public String myDocuments() throws Exception {
        return CloudStorage.getJson(portal.resolve("api/2.0/files/@my?count=1"), authorization)
                .getJSONObject("response").getJSONObject("current").getString("id");
    }

    @Override public List<DocSpacePath.Child> children(String parent) throws Exception {
        URI endpoint = portal.resolve("api/2.0/files/" + DocSpacePath.numericId(parent) + "/subfolders");
        JSONArray children = CloudStorage.getJson(endpoint, authorization).getJSONArray("response");
        List<DocSpacePath.Child> folders = new ArrayList<>();
        for (int i = 0; i < children.length(); i++) {
            JSONObject folder = children.getJSONObject(i);
            folders.add(new DocSpacePath.Child(folder.getString("id"), folder.getString("title")));
        }
        return folders;
    }

    @Override public String create(String parent, String title) throws Exception {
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
        HttpURLConnection request = connect(portal.resolve("api/2.0/files/" + target + "/upload"), true);
        try {
            request.setRequestMethod("POST");
            request.setDoOutput(true);
            String boundary = "inventory-" + UUID.randomUUID();
            byte[] header = ("--" + boundary + "\r\nContent-Disposition: form-data; name=\"File\"; filename=\""
                    + archive.getName() + "\"\r\nContent-Type: application/zip\r\n\r\n").getBytes(StandardCharsets.UTF_8);
            byte[] ending = ("\r\n--" + boundary + "--\r\n").getBytes(StandardCharsets.UTF_8);
            request.setRequestProperty("Content-Type", "multipart/form-data; boundary=" + boundary);
            request.setFixedLengthStreamingMode(archive.length() + header.length + ending.length);
            try (OutputStream output = request.getOutputStream(); InputStream data = new FileInputStream(archive)) {
                output.write(header);
                InventoryFiles.transfer(data, output, InventoryFiles.MAX_ARCHIVE + 1024 * 1024);
                output.write(ending);
            }
            return DocSpacePath.numericId(json(request).getJSONArray("response").getJSONObject(0).getString("id"));
        } finally {
            request.disconnect();
        }
    }

    Inventory restore(String id, InventoryFiles files) throws Exception {
        HttpURLConnection lookup = connect(portal.resolve("api/2.0/files/file/" + DocSpacePath.numericId(id) + "/presigneduri"), true);
        URI source;
        try {
            source = portal.resolve(json(lookup).getString("response"));
        } finally {
            lookup.disconnect();
        }
        for (int attempt = 0; attempt < 4; attempt++) {
            if (!"https".equalsIgnoreCase(source.getScheme()) || source.getHost() == null || source.getUserInfo() != null) {
                throw new IOException("DocSpace вернул неподдерживаемый адрес архива");
            }
            HttpURLConnection download = connect(source, false);
            try {
                int status = download.getResponseCode();
                if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308) {
                    String location = download.getHeaderField("Location");
                    if (location == null) throw new IOException("DocSpace не вернул адрес архива");
                    source = source.resolve(location);
                    continue;
                }
                CloudStorage.check(status);
                try (InputStream input = download.getInputStream()) { return files.restore(input); }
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

    private static JSONObject json(HttpURLConnection connection) throws Exception {
        CloudStorage.check(connection.getResponseCode());
        ByteArrayOutputStream output = new ByteArrayOutputStream();
        try (InputStream data = connection.getInputStream()) {
            InventoryFiles.transfer(data, output, 1024 * 1024);
        }
        return new JSONObject(output.toString("UTF-8"));
    }

    static String feedback(Exception error) {
        if (error instanceof DocSpacePath.Problem) return error.getMessage();
        if (error instanceof CloudStorage.HttpError) {
            int status = ((CloudStorage.HttpError) error).status;
            if (status == 401) return "Проверьте API-ключ DocSpace и срок его действия.";
            if (status == 403) return "Проверьте права ключа на доступ к файлам и создание папок.";
            if (status == 404) return "Проверьте адрес портала и ID папки или файла.";
            if (status == 429) return "Слишком много запросов. Повторите позже.";
            return "DocSpace ответил HTTP " + status + ".";
        }
        return "Проверьте адрес портала и подключение к сети.";
    }
}
