package inventory.boxes;

import android.net.Uri;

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
import java.util.LinkedHashMap;
import java.util.Map;
import java.util.UUID;

interface CloudStorage {
    Map<String, String> list() throws Exception;
    byte[] download(String cloudId) throws Exception;
    void upload(String name, File data) throws Exception;

    final class HttpError extends IOException {
        final int status;
        HttpError(int status) { super("HTTP " + status); this.status = status; }
    }

    static HttpURLConnection connect(URI address, String authorization) throws IOException {
        if (!"https".equalsIgnoreCase(address.getScheme()) || address.getHost() == null || address.getUserInfo() != null) {
            throw new IOException("Ожидался HTTPS-адрес");
        }
        HttpURLConnection request = (HttpURLConnection) address.toURL().openConnection();
        request.setInstanceFollowRedirects(false);
        request.setConnectTimeout(12_000);
        request.setReadTimeout(25_000);
        if (authorization != null) request.setRequestProperty("Authorization", authorization);
        return request;
    }

    static void check(int status) throws HttpError {
        if (status < 200 || status >= 300) throw new HttpError(status);
    }

    static byte[] read(HttpURLConnection request, int limit) throws IOException {
        check(request.getResponseCode());
        ByteArrayOutputStream result = new ByteArrayOutputStream();
        try (InputStream input = request.getInputStream()) { InventoryFiles.transfer(input, result, limit); }
        return result.toByteArray();
    }

    static JSONObject json(HttpURLConnection request, int limit) throws Exception {
        return new JSONObject(new String(read(request, limit), StandardCharsets.UTF_8));
    }

    static JSONObject getJson(URI address, String authorization) throws Exception {
        HttpURLConnection request = connect(address, authorization);
        try { return json(request, 5 * 1024 * 1024); }
        finally { request.disconnect(); }
    }

    static void multipart(URI address, String authorization, String type, String boundary, String header, File data) throws Exception {
        HttpURLConnection request = connect(address, authorization);
        byte[] prefix = header.getBytes(StandardCharsets.UTF_8);
        byte[] suffix = ("\r\n--" + boundary + "--\r\n").getBytes(StandardCharsets.UTF_8);
        try {
            request.setRequestMethod("POST");
            request.setDoOutput(true);
            request.setRequestProperty("Content-Type", type + "; boundary=" + boundary);
            request.setFixedLengthStreamingMode(prefix.length + data.length() + suffix.length);
            try (OutputStream output = request.getOutputStream(); InputStream input = new FileInputStream(data)) {
                output.write(prefix);
                InventoryFiles.transfer(input, output, SyncJournal.RECORD_LIMIT);
                output.write(suffix);
            }
            check(request.getResponseCode());
        } finally { request.disconnect(); }
    }

    final class Drive implements CloudStorage {
        private static final String API = "https://www.googleapis.com/drive/v3/";
        private final String authorization;

        Drive(String token) { authorization = "Bearer " + token; }

        String account() throws Exception {
            return getJson(URI.create(API + "about?fields=user(emailAddress)"), authorization)
                    .getJSONObject("user").getString("emailAddress");
        }

        @Override public Map<String, String> list() throws Exception {
            Map<String, String> result = new LinkedHashMap<>();
            String page = "";
            do {
                String url = API + "files?spaces=appDataFolder&pageSize=1000&fields=nextPageToken,files(id,name)"
                        + "&q=" + Uri.encode("name contains 'boxinv-sync-v1-'");
                if (!page.isEmpty()) url += "&pageToken=" + Uri.encode(page);
                JSONObject response = getJson(URI.create(url), authorization);
                JSONArray files = response.getJSONArray("files");
                for (int i = 0; i < files.length(); i++) {
                    JSONObject file = files.getJSONObject(i);
                    String id = SyncJournal.idFromName(file.getString("name"));
                    if (id != null) result.putIfAbsent(id, file.getString("id"));
                }
                page = response.optString("nextPageToken", "");
            } while (!page.isEmpty());
            return result;
        }

        @Override public byte[] download(String cloudId) throws Exception {
            HttpURLConnection request = connect(URI.create(API + "files/" + Uri.encode(cloudId) + "?alt=media"), authorization);
            try { return read(request, SyncJournal.RECORD_LIMIT); }
            finally { request.disconnect(); }
        }

        @Override public void upload(String name, File data) throws Exception {
            String boundary = "box-" + UUID.randomUUID();
            JSONObject metadata = new JSONObject().put("name", name).put("parents", new JSONArray().put("appDataFolder"));
            String header = "--" + boundary + "\r\nContent-Type: application/json; charset=UTF-8\r\n\r\n" + metadata
                    + "\r\n--" + boundary + "\r\nContent-Type: application/octet-stream\r\n\r\n";
            multipart(URI.create("https://www.googleapis.com/upload/drive/v3/files?uploadType=multipart"),
                    authorization, "multipart/related", boundary, header, data);
        }
    }

    final class Portal implements CloudStorage {
        private final URI base;
        private final String folder;
        private final String authorization;

        Portal(String address, String folder, String authorization) {
            base = portalAddress(address);
            this.folder = DocSpacePath.numericId(folder);
            this.authorization = authorization;
        }

        static URI portalAddress(String address) {
            URI uri;
            try { uri = URI.create(address); }
            catch (IllegalArgumentException invalid) { throw new IllegalArgumentException("Введите HTTPS-адрес портала."); }
            if (!"https".equalsIgnoreCase(uri.getScheme()) || uri.getHost() == null || uri.getUserInfo() != null
                    || uri.getQuery() != null || uri.getFragment() != null
                    || (!uri.getRawPath().isEmpty() && !uri.getRawPath().equals("/"))) {
                throw new IllegalArgumentException("Введите HTTPS-адрес портала без пути и параметров.");
            }
            return uri.resolve("/");
        }

        @Override public Map<String, String> list() throws Exception {
            Map<String, String> result = new LinkedHashMap<>();
            int offset = 0;
            while (true) {
                URI page = base.resolve("api/2.0/files/" + folder + "?count=100&withSubFolders=false&startIndex=" + offset);
                JSONObject listing = getJson(page, authorization).getJSONObject("response");
                if (!folder.equals(DocSpacePath.numericId(listing.getJSONObject("current").getString("id")))) {
                    throw new DocSpacePath.Problem("DocSpace вернул другую папку. Проверьте её ID.");
                }
                JSONArray files = listing.getJSONArray("files");
                for (int i = 0; i < files.length(); i++) {
                    JSONObject file = files.getJSONObject(i);
                    String id = SyncJournal.idFromName(file.getString("title"));
                    if (id != null) result.putIfAbsent(id, DocSpacePath.numericId(file.getString("id")));
                }
                int count = files.length() + listing.getJSONArray("folders").length();
                if (count == 0 || offset + count >= listing.getInt("total")) return result;
                offset += count;
            }
        }

        @Override public byte[] download(String cloudId) throws Exception {
            URI addr = base.resolve("api/2.0/files/file/" + DocSpacePath.numericId(cloudId) + "/presigneduri");
            URI signed = base.resolve(getJson(addr, authorization).getString("response"));
            for (int redirects = 0; redirects < 5; redirects++) {
                HttpURLConnection request = connect(signed, null);
                try {
                    int status = request.getResponseCode();
                    if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308) {
                        String location = request.getHeaderField("Location");
                        if (location == null) throw new HttpError(status);
                        signed = signed.resolve(location);
                        continue;
                    }
                    return read(request, SyncJournal.RECORD_LIMIT);
                } finally { request.disconnect(); }
            }
            throw new IOException("Не удалось получить файл DocSpace");
        }

        @Override public void upload(String name, File data) throws Exception {
            String boundary = "box-" + UUID.randomUUID();
            String header = "--" + boundary + "\r\nContent-Disposition: form-data; name=\"File\"; filename=\""
                    + name + "\"\r\nContent-Type: application/octet-stream\r\n\r\n";
            multipart(base.resolve("api/2.0/files/" + folder + "/upload"),
                    authorization, "multipart/form-data", boundary, header, data);
        }
    }
}
