package inventory.boxes;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.nio.charset.StandardCharsets;
import java.time.DateTimeException;
import java.time.Instant;
import java.time.ZoneId;
import java.time.ZonedDateTime;
import java.time.format.DateTimeFormatter;
import java.util.Locale;
import java.util.regex.Pattern;

/** Only trust a stable version number. All links are derived from fixed repository coordinates. */
final class GitHubRelease {
    private static final String REPO = "BYlbyshik/box-inventory";
    private static final String API = "https://api.github.com/repos/" + REPO + "/releases/latest";
    static final String RELEASES = "https://github.com/" + REPO + "/releases";
    private static final String APK = "BoxInventory.apk";
    private static final Pattern VERSION = Pattern.compile("(?:0|[1-9][0-9]{0,8})(?:\\.(?:0|[1-9][0-9]{0,8})){2}");

    static boolean newer(String candidate, String installed) {
        if (!VERSION.matcher(candidate).matches() || !VERSION.matcher(installed).matches()) return false;
        String[] parts = candidate.split("\\.");
        String[] local = installed.split("\\.");
        for (int i = 0; i < 3; i++) {
            int diff = Integer.parseInt(parts[i]) - Integer.parseInt(local[i]);
            if (diff != 0) return diff > 0;
        }
        return false;
    }

    static String download(String version) {
        if (!VERSION.matcher(version).matches()) throw new IllegalArgumentException();
        return RELEASES + "/download/v" + version + "/" + APK;
    }

    static class Unavailable extends IOException {
        Unavailable(String message) { super(message); }
    }

    /** Persist only these validated values. Never follow a URL restored from preferences. */
    static final class Asset {
        final String version, sha256;
        final long size;

        private Asset(String version, long size, String sha256) {
            this.version = version;
            this.size = size;
            this.sha256 = sha256;
        }

        static Asset restore(String version, long size, String sha256) {
            if (version == null || !VERSION.matcher(version).matches() || size < 1 || size > 256L * 1024 * 1024
                    || sha256 == null || !sha256.matches("[0-9a-f]{64}")) return null;
            return new Asset(version, size, sha256);
        }
    }

    static Asset parse(JSONObject release) throws Exception {
        String tag = release.getString("tag_name");
        if (!Boolean.FALSE.equals(release.get("draft")) || !Boolean.FALSE.equals(release.get("prerelease"))
                || !tag.startsWith("v") || !VERSION.matcher(tag.substring(1)).matches()) {
            throw new Unavailable("Не удалось определить стабильную версию.");
        }
        String version = tag.substring(1);
        JSONArray assets = release.getJSONArray("assets");
        for (int i = 0; i < assets.length(); i++) {
            JSONObject asset = assets.getJSONObject(i);
            if (!APK.equals(asset.optString("name")) || !"uploaded".equals(asset.optString("state"))
                    || !download(version).equals(asset.optString("browser_download_url"))) continue;
            String digest = asset.optString("digest");
            Object size = asset.opt("size");
            if (!(size instanceof Integer || size instanceof Long) || !digest.startsWith("sha256:"))
                throw new Unavailable("У выпуска нет размера или контрольной суммы APK. Повторите проверку позже.");
            Asset result = Asset.restore(version, ((Number) size).longValue(), digest.substring(7));
            if (result == null) throw new Unavailable("Неверный размер или контрольная сумма APK на GitHub.");
            return result;
        }
        throw new Unavailable("APK пока недоступен. Проверьте позже.");
    }

    private static boolean rateMessage(String body) {
        try {
            String message = new JSONObject(body).optString("message").toLowerCase(Locale.ROOT);
            return message.startsWith("api rate limit exceeded")
                    || message.startsWith("you have exceeded a secondary rate limit");
        } catch (org.json.JSONException invalid) { return false; }
    }

    private static long retryTime(String value, long now) {
        if (value == null) return 0;
        String valid = value.trim();
        if (valid.matches("[0-9]{1,6}")) return now + Long.parseLong(valid);
        try {
            return ZonedDateTime.parse(valid, DateTimeFormatter.RFC_1123_DATE_TIME).toEpochSecond();
        } catch (DateTimeException invalid) { return 0; }
    }

    /** The report uses only app-owned text, a numeric status and validated time values. */
    static String responseIssue(int code, String media, String body, String remaining,
                                String reset, String retryAfter, long now) {
        boolean html = media != null && media.split(";", 2)[0].trim().equalsIgnoreCase("text/html")
                || body.replaceFirst("^\\s*\uFEFF?", "").trim().startsWith("<");
        if (code == 200 && !html) return null;
        boolean exhausted = remaining != null && remaining.trim().equals("0");
        boolean limited = code == 429 || code == 403 && (exhausted || !html && rateMessage(body));
        long until = retryTime(retryAfter, now);
        if (until > now + 604800) until = 0;
        if (limited && exhausted && reset != null && reset.trim().matches("[0-9]{1,12}")) {
            long next = Long.parseLong(reset.trim());
            if (next <= now + 604800) until = Math.max(until, next);
        }
        String advice = until > now ? "Повторите после " + Instant.ofEpochSecond(until)
                .atZone(ZoneId.systemDefault()).format(DateTimeFormatter.ofPattern("dd.MM 'в' HH:mm:ss", Locale.ROOT)) + "." : null;
        String reason;
        if (limited) reason = "Лимит запросов. " + (advice != null ? advice : "Повторите через минуту или позже.");
        else if (html) reason = "Получена веб-страница. Проверьте вход в сеть и прокси.";
        else if (code == 403) reason = "Доступ запрещён. " + (advice != null ? advice : "Сравните сеть и настройки VPN на устройствах.");
        else if (code >= 300 && code < 400) reason = "Перенаправление. Проверьте вход в сеть и прокси.";
        else if (code == 404) reason = "Выпуск не найден. Откройте список версий.";
        else reason = advice != null ? advice : "Не удалось получить версию. Повторите позже.";
        return "HTTP " + code + " · " + reason;
    }

    static String errorBody(HttpURLConnection request) {
        try (InputStream input = request.getErrorStream()) {
            if (input == null) return "";
            byte[] data = new byte[16384];
            int length = 0;
            while (length < data.length) {
                int read = input.read(data, length, data.length - length);
                if (read <= 0) break;
                length += read;
            }
            return new String(data, 0, length, StandardCharsets.UTF_8);
        } catch (IOException ignored) { return ""; }
    }

    static Asset fetch() throws Exception {
        HttpURLConnection request = (HttpURLConnection) new URL(API).openConnection();
        request.setInstanceFollowRedirects(false);
        request.setConnectTimeout(8_000);
        request.setReadTimeout(12_000);
        request.setUseCaches(false);
        request.setRequestProperty("Accept", "application/vnd.github+json");
        request.setRequestProperty("User-Agent", "BoxInventory-Updates");
        try {
            int status = request.getResponseCode();
            String body;
            if (status == 200) {
                ByteArrayOutputStream result = new ByteArrayOutputStream();
                try (InputStream input = request.getInputStream()) {
                    InventoryFiles.transfer(input, result, 512 * 1024);
                }
                body = result.toString("UTF-8");
            } else body = errorBody(request);
            String issue = responseIssue(status, request.getContentType(), body,
                    request.getHeaderField("X-RateLimit-Remaining"), request.getHeaderField("X-RateLimit-Reset"),
                    request.getHeaderField("Retry-After"), Instant.now().getEpochSecond());
            if (issue != null) throw new Unavailable(issue);
            try { return parse(new JSONObject(body)); }
            catch (org.json.JSONException invalid) {
                throw new Unavailable("HTTP 200 · Ответ не похож на выпуск GitHub. Откройте список версий.");
            }
        } finally {
            request.disconnect();
        }
    }
}
