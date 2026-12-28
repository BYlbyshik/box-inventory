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

    private static void issues() {
        long now = 1760000000;
        String reset = Long.toString(now + 600);
        String secret = "Secret-portal-10.0.0.1";
        String denied = "{\"message\":\"" + secret + "\"}";
        String refusal = GitHubRelease.responseIssue(403, "", denied, "5", reset, secret, now);
        require(refusal.contains("403") && refusal.contains("запрещён") && !refusal.contains("Лимит")
                && !refusal.contains(secret) && !refusal.contains("после"));
        String limit = GitHubRelease.responseIssue(403, "", denied, "0", reset, secret, now);
        require(limit.contains("Лимит") && limit.contains("после") && !limit.contains(secret));
        String secondary = "{\"message\":\"You have exceeded a secondary rate limit. " + secret + "\"}";
        require(GitHubRelease.responseIssue(403, "", secondary, null, null, "60", now).contains("после"));
        String date = "Fri, 10 Oct 2025 09:00:00 GMT";
        require(GitHubRelease.responseIssue(403, "", denied, null, null, date, now).contains("после"));
        String html = "<html>" + secret;
        for (int code : new int[]{200, 403}) {
            String result = GitHubRelease.responseIssue(code, "text/html", html, null, null, null, now);
            require(result.contains("веб-страница") && !result.contains(secret) && !result.contains("Лимит"));
        }
        require(GitHubRelease.responseIssue(200, "", html, null, null, null, now).contains("веб-страница"));
        require(GitHubRelease.responseIssue(429, "", "", "0", "9999999999999999999999", "", now).contains("Лимит"));
        require(GitHubRelease.responseIssue(200, "", "{}", "0", reset, null, now) == null);
        System.out.println("OK  Android GitHub denial, HTML, retry headers and safe rate-limit diagnostics");
    }

    public static void main(String[] args) throws Exception {
        issues();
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
