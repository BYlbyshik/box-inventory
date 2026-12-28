package inventory.boxes;

import android.content.Context;
import android.content.Intent;
import android.content.pm.PackageInfo;
import android.content.pm.PackageManager;
import android.content.pm.Signature;
import android.net.Uri;
import android.os.Build;
import android.provider.Settings;

import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.net.HttpURLConnection;
import java.net.URI;
import java.security.MessageDigest;
import java.time.Instant;
import java.util.Arrays;
import java.util.concurrent.CancellationException;
import java.util.function.BooleanSupplier;
import java.util.function.IntConsumer;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

import static inventory.boxes.GitHubRelease.Asset;
import static inventory.boxes.GitHubRelease.Unavailable;

/** Download and verify in private storage. Only Android can approve installing the update. */
final class ApkUpdate {
    private static final Pattern NAME = Pattern.compile("boxes-([0-9]{1,9}\\.[0-9]{1,9}\\.[0-9]{1,9})-[a-f0-9]{64}\\.apk");

    static File directory(Context context) { return new File(context.getCacheDir(), "updates"); }

    private static File target(File dir, Asset asset) {
        return new File(dir, "boxes-" + asset.version + "-" + asset.sha256 + ".apk");
    }

    static boolean validName(String name) { return name != null && NAME.matcher(name).matches(); }

    static boolean cached(Context context, Asset asset) {
        if (asset == null) return false;
        File file = target(directory(context), asset);
        return file.isFile() && file.length() == asset.size;
    }

    static void cleanup(Context context, String installedVersion) {
        File[] files = directory(context).listFiles();
        if (files == null) return;
        long before = System.currentTimeMillis() - 3_600_000L;
        for (File file : files) {
            Matcher match = NAME.matcher(file.getName());
            if (match.matches() ? !GitHubRelease.newer(match.group(1), installedVersion)
                    : file.getName().startsWith("pending-") && file.lastModified() < before) file.delete();
        }
    }

    static boolean canInstall(Context context) {
        try { return context.getPackageManager().canRequestPackageInstalls(); }
        catch (RuntimeException unavailable) { return false; }
    }

    static Intent permission(Context context) {
        return new Intent(Settings.ACTION_MANAGE_UNKNOWN_APP_SOURCES,
                Uri.fromParts("package", context.getPackageName(), null));
    }

    /** Called only after download() has rechecked the file in this process. */
    static Intent install(Context context, Asset asset) {
        if (!cached(context, asset)) throw new IllegalStateException("Нет файла обновления.");
        Uri uri = UpdateShare.uri(target(directory(context), asset).getName());
        return new Intent(Intent.ACTION_VIEW).setDataAndType(uri, UpdateShare.TYPE)
                .addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION);
    }

    // Android 9 and 10 only collect archive signing certificates with the legacy flag.
    @SuppressWarnings("deprecation")
    private static int signingFlags() {
        return PackageManager.GET_SIGNING_CERTIFICATES |
                (Build.VERSION.SDK_INT <= Build.VERSION_CODES.Q ? PackageManager.GET_SIGNATURES : 0);
    }

    @SuppressWarnings("deprecation")
    private static Signature[] currentSigners(PackageInfo info) throws Unavailable {
        Signature[] signers = info.signingInfo == null ? null : info.signingInfo.getApkContentsSigners();
        if ((signers == null || signers.length == 0) && Build.VERSION.SDK_INT <= Build.VERSION_CODES.Q)
            signers = info.signatures;
        if (signers == null || signers.length == 0 || Arrays.asList(signers).contains(null))
            throw new Unavailable("Не удалось проверить подпись APK.");
        return signers;
    }

    static void download(Context context, Asset asset, IntConsumer percent, BooleanSupplier cancelled) throws Exception {
        PackageManager manager = context.getPackageManager();
        PackageInfo local = manager.getPackageInfo(context.getPackageName(), signingFlags());
        if (!GitHubRelease.newer(asset.version, local.versionName))
            throw new Unavailable("Версия уже установлена. Проверьте обновления ещё раз.");
        stage(directory(context), asset, percent, cancelled, file -> {
            PackageInfo update = manager.getPackageArchiveInfo(file.getAbsolutePath(), signingFlags());
            if (update == null || !local.packageName.equals(update.packageName) ||
                    !asset.version.equals(update.versionName) || update.getLongVersionCode() <= local.getLongVersionCode())
                throw new Unavailable("APK не подходит для обновления этой версии «Коробок».");
            if (!Arrays.equals(currentSigners(local), currentSigners(update)))
                throw new Unavailable("Подпись APK отличается от установленного приложения. Обновление остановлено.");
        });
    }

    interface Verifier { void check(File apk) throws Unavailable; }

    private static void checkCancellation(BooleanSupplier cancelled) {
        if (cancelled.getAsBoolean() || Thread.currentThread().isInterrupted()) throw new CancellationException();
    }

    /** Every transfer owns its temporary file. An old cancellation cannot remove a newer request's result. */
    static File stage(File dir, Asset asset, IntConsumer percent, BooleanSupplier cancelled, Verifier verifier)
            throws Exception {
        checkCancellation(cancelled);
        File file = target(dir, asset);
        if (file.isFile() && file.length() == asset.size && matches(file, asset, cancelled)) {
            try { verifier.check(file); }
            catch (Unavailable invalid) {
                file.delete();
                throw invalid;
            }
            checkCancellation(cancelled);
            percent.accept(100);
            return file;
        }
        // A corrupt cache must not keep showing "ready" if the following transfer fails.
        if (file.isFile()) file.delete();
        if (!dir.isDirectory() && !dir.mkdirs() && !dir.isDirectory())
            throw new Unavailable("Не удалось открыть папку обновлений. Проверьте свободное место.");
        if (dir.getUsableSpace() < asset.size)
            throw new Unavailable("Недостаточно места для обновления. Освободите память на устройстве.");
        File temp = File.createTempFile("pending-", ".apk", dir);
        try {
            transfer(temp, asset, percent, cancelled);
            checkCancellation(cancelled);
            if (!matches(temp, asset, cancelled))
                throw new Unavailable("Контрольная сумма APK не совпала. Повторите загрузку.");
            verifier.check(temp);
            checkCancellation(cancelled);
            if (!temp.renameTo(file)) throw new Unavailable("Не удалось сохранить обновление. Проверьте свободное место.");
            percent.accept(100);
            return file;
        } finally {
            temp.delete();
        }
    }

    private static boolean matches(File file, Asset asset, BooleanSupplier cancelled) throws Exception {
        MessageDigest digest = MessageDigest.getInstance("SHA-256");
        try (FileInputStream input = new FileInputStream(file)) {
            byte[] data = new byte[64 * 1024];
            for (int n; (n = input.read(data)) != -1; ) {
                checkCancellation(cancelled);
                digest.update(data, 0, n);
            }
        }
        StringBuilder hex = new StringBuilder(64);
        for (byte b : digest.digest()) hex.append(Character.forDigit((b & 255) >> 4, 16)).append(Character.forDigit(b & 15, 16));
        return asset.sha256.contentEquals(hex);
    }

    private static URI redirect(String location) throws Unavailable {
        if (location != null) {
            try {
                URI next = URI.create(location);
                String host = next.getRawAuthority();
                if ("https".equals(next.getScheme()) && next.getRawFragment() == null &&
                        ("release-assets.githubusercontent.com".equals(host) || "objects.githubusercontent.com".equals(host)
                                || "github-releases.githubusercontent.com".equals(host))) return next;
            } catch (IllegalArgumentException ignored) { }
        }
        throw new Unavailable("Неизвестный адрес загрузки APK. Проверьте сеть и прокси.");
    }

    private static void transfer(File temp, Asset asset, IntConsumer percent, BooleanSupplier cancelled)
            throws IOException {
        URI url = URI.create(GitHubRelease.download(asset.version));
        for (int hop = 0; hop < 4; hop++) {
            checkCancellation(cancelled);
            HttpURLConnection request = (HttpURLConnection) url.toURL().openConnection();
            request.setInstanceFollowRedirects(false);
            request.setConnectTimeout(8_000);
            request.setReadTimeout(12_000);
            request.setUseCaches(false);
            request.setRequestProperty("User-Agent", "BoxInventory-Updates");
            request.setRequestProperty("Accept-Encoding", "identity");
            try {
                int status = request.getResponseCode();
                checkCancellation(cancelled);
                if (status == 301 || status == 302 || status == 303 || status == 307 || status == 308) {
                    url = redirect(request.getHeaderField("Location"));
                    continue;
                }
                String problem = GitHubRelease.responseIssue(status, request.getContentType(),
                        status == 200 ? "" : GitHubRelease.errorBody(request),
                        request.getHeaderField("X-RateLimit-Remaining"), request.getHeaderField("X-RateLimit-Reset"),
                        request.getHeaderField("Retry-After"), Instant.now().getEpochSecond());
                if (problem != null) throw new Unavailable(problem);
                long declared = request.getContentLengthLong();
                if (declared >= 0 && declared != asset.size)
                    throw new Unavailable("Размер APK отличается от указанного на GitHub.");
                try (InputStream input = request.getInputStream(); FileOutputStream out = new FileOutputStream(temp)) {
                    byte[] data = new byte[64 * 1024];
                    long total = 0;
                    int previous = -1;
                    for (int n; (n = input.read(data)) != -1; ) {
                        checkCancellation(cancelled);
                        if ((total += n) > asset.size) throw new Unavailable("Размер APK превышает указанный на GitHub.");
                        out.write(data, 0, n);
                        int current = (int) Math.min(99, total * 100 / asset.size);
                        if (current != previous) percent.accept(current);
                        previous = current;
                    }
                    if (total != asset.size) throw new Unavailable("APK скачан не полностью. Повторите загрузку.");
                }
                return;
            } finally {
                request.disconnect();
            }
        }
        throw new Unavailable("Слишком много перенаправлений при загрузке APK.");
    }
}
