package inventory.boxes;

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
import java.util.UUID;

final class DocSpace {
    private final URI portal;
    private final String token;

    DocSpace(String address, String token) {
        URI uri = URI.create(address);
        if (!"https".equalsIgnoreCase(uri.getScheme()) || uri.getHost() == null
                || uri.getUserInfo() != null || uri.getQuery() != null || uri.getFragment() != null
                || (!uri.getPath().isEmpty() && !uri.getPath().equals("/")) || token.isEmpty()) {
            throw new IllegalArgumentException("Введите HTTPS-адрес портала и OAuth-токен");
        }
        portal = uri.resolve("/");
        this.token = token;
    }

    String upload(File archive, String folder) throws Exception {
        String target = folder.isEmpty() ? "@my" : numericId(folder);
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
            return json(request).getJSONArray("response").getJSONObject(0).getString("id");
        } finally {
            request.disconnect();
        }
    }

    Inventory restore(String id, InventoryFiles files) throws Exception {
        HttpURLConnection lookup = connect(portal.resolve("api/2.0/files/file/" + numericId(id) + "/presigneduri"), true);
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
                check(status);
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
            connection.setRequestProperty("Authorization", "Bearer " + token);
            connection.setRequestProperty("Accept", "application/json");
        }
        return connection;
    }

    private static JSONObject json(HttpURLConnection connection) throws Exception {
        check(connection.getResponseCode());
        ByteArrayOutputStream output = new ByteArrayOutputStream();
        try (InputStream data = connection.getInputStream()) {
            InventoryFiles.transfer(data, output, 1024 * 1024);
        }
        return new JSONObject(output.toString("UTF-8"));
    }

    private static void check(int status) throws IOException {
        if (status >= 200 && status < 300) return;
        if (status == 401 || status == 403) throw new IOException("Проверьте токен и права доступа к DocSpace");
        throw new IOException("DocSpace ответил HTTP " + status);
    }

    static String numericId(String id) {
        if (!id.matches("[1-9][0-9]{0,9}")) throw new IllegalArgumentException("Введите числовой ID");
        return id;
    }
}
