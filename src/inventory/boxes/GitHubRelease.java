package inventory.boxes;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;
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

    static String parse(JSONObject release) throws Exception {
        String tag = release.getString("tag_name");
        if (!Boolean.FALSE.equals(release.get("draft")) || !Boolean.FALSE.equals(release.get("prerelease"))
                || !tag.startsWith("v") || !VERSION.matcher(tag.substring(1)).matches()) {
            throw new Unavailable("Не удалось определить стабильную версию.");
        }
        String version = tag.substring(1);
        JSONArray assets = release.getJSONArray("assets");
        for (int i = 0; i < assets.length(); i++) {
            JSONObject asset = assets.getJSONObject(i);
            if (APK.equals(asset.optString("name")) && "uploaded".equals(asset.optString("state"))
                    && asset.optLong("size", 0) > 0 && download(version).equals(asset.optString("browser_download_url"))) {
                return version;
            }
        }
        throw new Unavailable("APK пока недоступен. Проверьте позже.");
    }

    static String fetch() throws Exception {
        HttpURLConnection request = (HttpURLConnection) new URL(API).openConnection();
        request.setInstanceFollowRedirects(false);
        request.setConnectTimeout(8_000);
        request.setReadTimeout(12_000);
        request.setUseCaches(false);
        request.setRequestProperty("Accept", "application/vnd.github+json");
        request.setRequestProperty("User-Agent", "BoxInventory-Updates");
        try {
            int status = request.getResponseCode();
            if (status == 403 || status == 429)
                throw new Unavailable("GitHub ограничил запросы. Повторите позже.");
            if (status != 200) throw new Unavailable("GitHub вернул HTTP " + status + ". Повторите позже.");
            ByteArrayOutputStream result = new ByteArrayOutputStream();
            try (InputStream input = request.getInputStream()) {
                InventoryFiles.transfer(input, result, 512 * 1024);
            }
            return parse(new JSONObject(result.toString("UTF-8")));
        } finally {
            request.disconnect();
        }
    }
}
