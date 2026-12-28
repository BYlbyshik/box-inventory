package inventory.boxes;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.ByteArrayInputStream;
import java.io.File;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URL;
import java.net.URLConnection;
import java.net.URLStreamHandler;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.concurrent.CancellationException;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.atomic.AtomicInteger;

/** Runs in a test emulator's app_process without touching the application or its data. */
public final class ReleaseChecks {
    private static void require(boolean valid) { if (!valid) throw new AssertionError(); }

    private static void reject(JSONObject release) throws Exception {
        try {
            GitHubRelease.parse(release);
            throw new AssertionError("Unexpected release accepted");
        } catch (GitHubRelease.Unavailable correct) { }
    }

    private static final String HASH = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
    private static final String CDN = "https://release-assets.githubusercontent.com/asset?temporary-secret";
    private static String redirect, bytes = "abc";
    private static int requests;

    private static final class Download extends HttpURLConnection {
        final boolean first;

        Download(URL url) {
            super(url);
            first = url.toString().equals(GitHubRelease.download("1.10.0"));
            require(first || CDN.equals(url.toString()));
            requests++;
        }

        @Override public int getResponseCode() {
            require(!getInstanceFollowRedirects() && getRequestProperty("Authorization") == null);
            require("identity".equals(getRequestProperty("Accept-Encoding")));
            return first ? 302 : 200;
        }
        @Override public String getHeaderField(String key) { return "Location".equals(key) ? redirect : null; }
        @Override public String getContentType() { return "application/octet-stream"; }
        @Override public long getContentLengthLong() { return -1; }
        @Override public InputStream getInputStream() {
            require(!first);
            return new ByteArrayInputStream(bytes.getBytes(StandardCharsets.UTF_8));
        }
        @Override public void connect() {}
        @Override public void disconnect() {}
        @Override public boolean usingProxy() { return false; }
    }

    private static void transfers() throws Exception {
        URL.setURLStreamHandlerFactory(protocol -> {
            if ("jar".equals(protocol) || "file".equals(protocol)) return null;
            require("https".equals(protocol));
            return new URLStreamHandler() {
                @Override protected URLConnection openConnection(URL url) { return new Download(url); }
            };
        });
        File dir = Files.createTempDirectory(new File("/data/local/tmp").toPath(), "box-apk-").toFile();
        GitHubRelease.Asset asset = GitHubRelease.Asset.restore("1.10.0", 3, HASH);
        AtomicInteger checks = new AtomicInteger();
        ApkUpdate.Verifier verify = file -> {
            require(file.length() == 3);
            checks.incrementAndGet();
        };
        try {
            for (String invalid : new String[]{null, CDN.replace("https:", "http:"),
                    CDN.replace(".com/", ".com.example/"), CDN.replace(".com/", ".com@evil.example/"),
                    CDN.replace(".com/", ".com:5555/"), CDN + "#fragment"}) {
                redirect = invalid;
                try {
                    ApkUpdate.stage(dir, asset, p -> {}, () -> false, verify);
                    throw new AssertionError("Unexpected redirect accepted");
                } catch (GitHubRelease.Unavailable denied) {
                    require(!denied.getMessage().contains("temporary-secret"));
                }
            }

            redirect = CDN;
            for (String damaged : new String[]{"ab", "abcd", "xyz"}) {
                bytes = damaged;
                try {
                    ApkUpdate.stage(dir, asset, p -> require(p < 100), () -> false, verify);
                    throw new AssertionError("Unexpected APK accepted");
                } catch (GitHubRelease.Unavailable denied) {
                    require(dir.list().length == 0 && checks.get() == 0);
                }
            }
            bytes = "abc";
            AtomicBoolean cancelled = new AtomicBoolean();
            try {
                ApkUpdate.stage(dir, asset, p -> cancelled.set(true), cancelled::get, verify);
                throw new AssertionError("Cancellation ignored");
            } catch (CancellationException expected) {
                require(dir.list().length == 0 && checks.get() == 0);
            }
            try {
                ApkUpdate.stage(dir, asset, p -> require(p < 100), () -> false, apk -> {
                    throw new GitHubRelease.Unavailable("Test APK signer mismatch");
                });
                throw new AssertionError("Installer reached after failed package verification");
            } catch (GitHubRelease.Unavailable denied) {
                require(dir.list().length == 0 && denied.getMessage().contains("signer"));
            }

            AtomicInteger percent = new AtomicInteger();
            File ready = ApkUpdate.stage(dir, asset, percent::set, () -> false, verify);
            require(percent.get() == 100 && checks.get() == 1 && dir.list().length == 1);
            require(ApkUpdate.validName(ready.getName()) && !ApkUpdate.validName("../" + ready.getName()));
            int earlier = requests;
            File cached = ApkUpdate.stage(dir, asset, p -> {}, () -> false, verify);
            require(ready.equals(cached) && checks.get() == 2 && requests == earlier);
            Files.write(ready.toPath(), new byte[]{1, 2, 3});
            ApkUpdate.stage(dir, asset, p -> {}, () -> false, verify);
            require(requests == earlier + 2 && checks.get() == 3 && Files.readAllBytes(ready.toPath())[0] == 'a');
            System.out.println("OK  Android APK redirects, size, SHA-256, cancellation, verification and cache recheck");
        } finally {
            for (File file : dir.listFiles()) file.delete();
            dir.delete();
        }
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
                .put("size", 45).put("browser_download_url", expected).put("digest", "sha256:" + HASH);
        JSONObject release = new JSONObject().put("tag_name", "v1.10.0").put("prerelease", false)
                .put("draft", false).put("assets", new JSONArray().put(new JSONObject()).put(asset));
        GitHubRelease.Asset result = GitHubRelease.parse(release);
        require(result.version.equals("1.10.0") && result.size == 45 && result.sha256.equals(HASH));
        require(GitHubRelease.Asset.restore("../1.2.3", 45, HASH) == null);
        require(GitHubRelease.Asset.restore("1.2.3", 45, "bad") == null);
        require(GitHubRelease.Asset.restore("1.2.3", 45, null) == null);
        asset.remove("digest");
        reject(release);
        for (String invalid : new String[]{HASH, "sha256:" + HASH + "0", "sha256:" + HASH.substring(1), "sha1:" + HASH}) {
            asset.put("digest", invalid);
            reject(release);
        }
        asset.put("digest", "sha256:" + HASH);
        for (Object invalid : new Object[]{Long.MAX_VALUE, -1, "45", 2.5}) {
            asset.put("size", invalid);
            reject(release);
        }
        asset.put("size", 45);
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
        if (args.length > 0 && args[0].equals("live")) System.out.println("GitHub latest: " + GitHubRelease.fetch().version);
        else transfers();
    }
}
