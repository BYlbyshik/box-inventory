package inventory.boxes;

import android.content.Context;
import android.content.SharedPreferences;
import android.net.ConnectivityManager;
import android.net.NetworkCapabilities;
import android.os.Handler;
import android.os.Looper;

import java.util.concurrent.CancellationException;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;

/** One process-wide update worker. Never block sync, retain a stopped activity, or launch UI in the background. */
final class UpdateSession {
    private static UpdateSession shared;

    static UpdateSession get(Context context) {
        if (shared == null) shared = new UpdateSession(context.getApplicationContext());
        return shared;
    }

    private final Context app;
    private final Handler main = new Handler(Looper.getMainLooper());
    private final ExecutorService worker = Executors.newSingleThreadExecutor(
            task -> new Thread(task, "GitHub updates"));
    private AppUpdates visible;
    private final SharedPreferences prefs;
    boolean checking, loading;
    volatile boolean cancelling;
    private boolean automaticDownload;
    int progress;
    GitHubRelease.Asset latest;
    String issue, stage;
    long completed;

    private UpdateSession(Context app) {
        this.app = app;
        prefs = app.getSharedPreferences("app-updates", Context.MODE_PRIVATE);
        latest = GitHubRelease.Asset.restore(prefs.getString("latest", ""), prefs.getLong("size", 0),
                prefs.getString("sha256", ""));
        boolean sameVersion = BuildConfig.VERSION_NAME.equals(prefs.getString("client", ""));
        issue = sameVersion ? prefs.getString("issue", "") : "";
        stage = prefs.getString("stage", "");
        completed = prefs.getLong("completed", 0);
        worker.execute(() -> ApkUpdate.cleanup(app, BuildConfig.VERSION_NAME));
    }

    void resume(AppUpdates view) {
        visible = view;
        long age = System.currentTimeMillis() - prefs.getLong("attempt", 0);
        boolean due = !BuildConfig.VERSION_NAME.equals(prefs.getString("client", ""))
                || age < 0 || age >= TimeUnit.DAYS.toMillis(1);
        if (due && autoCheck()) check();
        else prepareIfAllowed();
        changed();
    }

    void pause(AppUpdates view) { if (visible == view) visible = null; }

    private void changed() { if (visible != null) visible.refresh(); }

    boolean autoCheck() { return prefs.getBoolean("auto", true); }
    boolean wifi() { return prefs.getBoolean("wifi", false); }

    void preferences(boolean auto, boolean wifi) {
        prefs.edit().putBoolean("auto", auto).putBoolean("wifi", wifi).remove("skip").apply();
        if (loading && automaticDownload && (!auto || !wifi)) cancel();
        if (auto && (latest == null || (wifi && !issue.isEmpty()))) check();
        else prepareIfAllowed();
        changed();
    }

    boolean available() {
        return latest != null && GitHubRelease.newer(latest.version, BuildConfig.VERSION_NAME);
    }

    boolean ready() { return available() && ApkUpdate.cached(app, latest); }

    private boolean freeWifi() {
        try {
            ConnectivityManager manager = app.getSystemService(ConnectivityManager.class);
            NetworkCapabilities network = manager.getNetworkCapabilities(manager.getActiveNetwork());
            return network != null && network.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)
                    && network.hasCapability(NetworkCapabilities.NET_CAPABILITY_NOT_METERED);
        } catch (RuntimeException unavailable) { return false; }
    }

    private void prepareIfAllowed() {
        if (visible == null || checking || loading || !autoCheck() || !wifi() || !available() || ready()
                || !issue.isEmpty() || latest.version.equals(prefs.getString("skip", ""))) return;
        if (freeWifi()) start(true);
    }

    private void save(String operation, String message) {
        completed = System.currentTimeMillis();
        issue = message;
        stage = operation;
        SharedPreferences.Editor editor = prefs.edit().putLong("completed", completed)
                .putString("client", BuildConfig.VERSION_NAME).putString("stage", stage).putString("issue", issue);
        if (latest != null) editor.putString("latest", latest.version).putLong("size", latest.size)
                .putString("sha256", latest.sha256);
        editor.apply();
        changed();
    }

    void check() {
        if (checking || loading) return;
        checking = true;
        prefs.edit().putLong("attempt", System.currentTimeMillis()).apply();
        changed();
        worker.execute(() -> {
            try {
                GitHubRelease.Asset release = GitHubRelease.fetch();
                main.post(() -> {
                    latest = release;
                    checking = false;
                    save("Проверка обновлений", "");
                    prepareIfAllowed();
                });
            } catch (Exception failure) {
                main.post(() -> {
                    checking = false;
                    save("Проверка обновлений", explain(failure, "Не удалось проверить GitHub. Проверьте сеть и повторите."));
                });
            }
        });
    }

    void cancel() {
        if (!loading) return;
        prefs.edit().putString("skip", latest.version).apply();
        cancelling = true;
        changed();
    }

    void start(boolean automatic) {
        if (checking || loading || !available()) return;
        GitHubRelease.Asset release = latest;
        loading = true;
        automaticDownload = automatic;
        cancelling = false;
        progress = ready() ? 100 : 0;
        issue = "";
        changed();
        worker.execute(() -> {
            try {
                ApkUpdate.download(app, release, percent -> main.post(() -> {
                    if (progress != percent) {
                        progress = percent;
                        changed();
                    }
                }), new java.util.function.BooleanSupplier() {
                    long nextCheck;
                    @Override public boolean getAsBoolean() {
                        if (cancelling) return true;
                        long now = android.os.SystemClock.elapsedRealtime();
                        if (!automatic || now < nextCheck) return false;
                        nextCheck = now + 500;
                        return !freeWifi();
                    }
                });
                main.post(() -> finish(release, null));
            } catch (Exception failure) {
                main.post(() -> finish(release, failure));
            }
        });
    }

    private void finish(GitHubRelease.Asset release, Exception failure) {
        loading = false;
        boolean stopped = cancelling || failure instanceof CancellationException;
        cancelling = false;
        String error = "";
        if (!stopped && failure != null) {
            error = explain(failure, "Не удалось загрузить обновление. Проверьте сеть и свободное место.");
        }
        save("Загрузка обновления", error);
        // Only a tap in the currently visible settings screen may lead to Android's confirmation.
        if (!stopped && failure == null && !automaticDownload && visible != null) visible.install(release);
    }

    void installError(String error) { save("Установка обновления", error); }

    private static String explain(Exception failure, String fallback) {
        if (failure instanceof GitHubRelease.Unavailable) return failure.getMessage();
        if (failure instanceof java.net.UnknownHostException)
            return "Адрес GitHub недоступен. Проверьте интернет и DNS.";
        if (failure instanceof javax.net.ssl.SSLException)
            return "Не удалось проверить защищённое соединение с GitHub. Проверьте дату и время.";
        if (failure instanceof java.net.SocketTimeoutException)
            return "GitHub не ответил вовремя. Повторите позже.";
        return fallback;
    }
}
