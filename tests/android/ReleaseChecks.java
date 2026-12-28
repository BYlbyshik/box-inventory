package inventory.boxes;

import org.json.JSONArray;
import org.json.JSONObject;

/** Runs in a test emulator's app_process without touching the application or its data. */
public final class ReleaseChecks {
    private static void require(boolean valid) { if (!valid) throw new AssertionError(); }

    private static void reject(JSONObject release) throws Exception {
        try {
            GitHubRelease.parse(release);
            throw new AssertionError("Unexpected release accepted");
        } catch (GitHubRelease.Unavailable correct) { }
    }

    public static void main(String[] args) throws Exception {
        require(GitHubRelease.newer("1.10.0", "1.9.9"));
        require(GitHubRelease.newer("2.0.0", "1.99.99"));
        require(!GitHubRelease.newer("1.7.0", "1.7.0"));
        require(!GitHubRelease.newer("1.6.1", "1.7.0"));
        for (String invalid : new String[]{"", "v2.0.0", "2.0", "2.0.0-beta", "2.00.0", "2.0.0/path", "2147483648.0.0"})
            require(!GitHubRelease.newer(invalid, "1.0.0"));
        String expected = "https://github.com/BYlbyshik/box-inventory/releases/download/v1.10.0/BoxInventory.apk";
        require(expected.equals(GitHubRelease.download("1.10.0")));
        JSONObject asset = new JSONObject().put("name", "BoxInventory.apk").put("state", "uploaded")
                .put("size", 45).put("browser_download_url", expected);
        JSONObject release = new JSONObject().put("tag_name", "v1.10.0").put("prerelease", false)
                .put("draft", false).put("assets", new JSONArray().put(new JSONObject()).put(asset));
        require(GitHubRelease.parse(release).equals("1.10.0"));
        reject(release.put("draft", true));
        reject(release.put("draft", false).put("prerelease", true));
        reject(release.put("prerelease", false).put("tag_name", "v1.10.0-beta"));
        release.put("tag_name", "v1.10.0");
        asset.put("name", "other.apk");
        reject(release);
        asset.put("name", "BoxInventory.apk").put("size", 0);
        reject(release);
        asset.put("size", 55).put("state", "starter");
        reject(release);
        asset.put("state", "uploaded").put("browser_download_url", expected.replace("github.com", "github.com.invalid"));
        reject(release);
        System.out.println("OK  Android release versions, stable tags, file availability and trusted links");
        if (args.length > 0 && args[0].equals("live")) System.out.println("GitHub latest: " + GitHubRelease.fetch());
    }
}
