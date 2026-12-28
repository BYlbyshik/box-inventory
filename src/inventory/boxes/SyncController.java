package inventory.boxes;

import android.accounts.Account;
import android.app.job.JobInfo;
import android.app.job.JobScheduler;
import android.content.ComponentName;
import android.content.Context;
import android.content.SharedPreferences;
import android.os.Handler;
import android.os.Looper;
import android.net.wifi.WifiManager;
import android.security.keystore.KeyGenParameterSpec;
import android.security.keystore.KeyProperties;
import android.util.Base64;

import com.google.android.gms.auth.api.identity.AuthorizationRequest;
import com.google.android.gms.auth.api.identity.AuthorizationResult;
import com.google.android.gms.auth.api.identity.ClearTokenRequest;
import com.google.android.gms.auth.api.identity.Identity;
import com.google.android.gms.common.api.Scope;
import com.google.android.gms.tasks.Tasks;

import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.security.KeyStore;
import java.util.Collections;
import java.util.Map;
import java.util.Set;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;
import java.util.function.Consumer;

import javax.crypto.Cipher;
import javax.crypto.KeyGenerator;
import javax.crypto.SecretKey;
import javax.crypto.spec.GCMParameterSpec;

final class SyncController {
    static final int SEND_JOB = 4921, POLL_JOB = 4922;
    private static final String DRIVE_SCOPE = "https://www.googleapis.com/auth/drive.appdata";
    private static final String KEY = "boxinventory-docspace-access";
    private static SyncController instance;

    static synchronized SyncController get(Context context) {
        if (instance == null) instance = new SyncController(context.getApplicationContext());
        return instance;
    }

    private final Context context;
    private final SharedPreferences settings;
    private final InventoryFiles files;
    private final SyncJournal deviceJournal;
    private SyncJournal journal;
    private final ExecutorService worker = Executors.newSingleThreadExecutor();
    private final Handler main = new Handler(Looper.getMainLooper());
    private final Object network = new Object();
    private volatile long lastSync;
    private volatile String status = "";
    private volatile DocSpaceIssue portalIssue;
    private volatile long revision;
    private boolean running;
    private boolean rerun;
    private volatile Runnable observer;
    private MeshNode mesh;
    private WifiManager.MulticastLock meshWifi;
    private long meshGeneration, meshExchanges;

    private SyncController(Context context) {
        this.context = context;
        settings = context.getSharedPreferences("cloud-sync", Context.MODE_PRIVATE);
        files = new InventoryFiles(context.getFilesDir());
        deviceJournal = new SyncJournal(context.getFilesDir(), files);
        String scope = settings.getString("activeMeshCatalog", "");
        journal = scope.matches("[0-9a-f]{64}") ? meshJournal(scope) : deviceJournal;
        lastSync = settings.getLong("lastSync", 0);
    }

    synchronized Inventory load() throws Exception { return journal.inventory(); }
    synchronized boolean hasJournal() { return journal.active(); }
    synchronized Inventory edit(Consumer<Inventory> mutation) throws Exception {
        Inventory before = journal.inventory();
        Inventory changed = Inventory.decode(before.encode());
        mutation.accept(changed);
        if (journal.active()) journal.update(before, changed);
        else {
            files.save(changed);
            files.sweep(changed);
        }
        revision++;
        if (connected()) {
            scheduleUpload();
            request();
        }
        return changed;
    }

    synchronized Inventory restore(java.io.InputStream input) throws Exception {
        if (journal.active()) {
            if (input != null) input.close();
            throw new IOException("Откройте общую базу, чтобы загрузить коробки из облака");
        }
        Inventory restored = files.restore(input);
        files.sweep(restored);
        revision++;
        return restored;
    }

    private synchronized String pendingFolder() { return settings.getString("folder", ""); }
    synchronized String folderPath() {
        String oldId = pendingFolder();
        return settings.getString("folderPath", oldId.isEmpty() ? DocSpacePath.DEFAULT : oldId);
    }
    synchronized String portal() { return settings.getString("portal", ""); }
    boolean connected() { return !settings.getString("mode", "").isEmpty(); }
    boolean meshConnected() { return settings.getString("mode", "").equals("mesh"); }
    boolean hasMeshCatalog() { return settings.getBoolean("meshInitialized", false); }
    boolean showingMeshCatalog() { return !settings.getString("activeMeshCatalog", "").isEmpty(); }
    String accountLabel() { return settings.getString("label", ""); }
    long revision() { return revision; }
    long lastSync() { return lastSync; }
    String status() { return status; }
    DocSpaceIssue portalIssue() { return portalIssue; }
    synchronized void observe(Runnable listener) { observer = listener; }
    synchronized void removeObserver(Runnable listener) { if (observer == listener) observer = null; }

    void connectDrive(String token) throws Exception {
        synchronized (network) {
            CloudStorage.Drive drive = new CloudStorage.Drive(token);
            String email = drive.account();
            if (email.isEmpty()) throw new IOException("Google не вернул адрес аккаунта");
            Map<String, String> listing = drive.list();
            saveConfig(settings.edit().putString("mode", "google").putString("email", email)
                    .putString("label", email).remove("secretIv").remove("secret").remove("activeMeshCatalog"),
                    deviceJournal);
            synchronize(drive, listing);
        }
    }

    void connectPortal(DocSpace client, String path) throws Exception {
        synchronized (network) {
            String host = client.portal.toString();
            String folder = DocSpacePath.resolve(path, client);
            CloudStorage.Portal provider = new CloudStorage.Portal(client, folder);
            Map<String, String> listing = provider.list();
            String label = client.portal.getAuthority() + " · " + path
                    + (path.equals(folder) ? "" : " · ID " + folder);
            client.begin(DocSpaceIssue.Step.SAVE);
            saveConfig(withSecret(settings.edit().putString("mode", "docspace").putString("portal", host)
                    .putString("folder", folder).putString("folderPath", path).putString("label", label)
                    .remove("activeMeshCatalog"), client.authorization), deviceJournal);
            client.saved = true;
            try { synchronize(provider, listing); }
            catch (Exception failure) { throw recordIssue(client.issue(failure)); }
        }
    }

    private DocSpaceIssue recordIssue(DocSpaceIssue issue) {
        portalIssue = issue;
        status = issue.title;
        notifyObserver();
        return issue;
    }

    void connectMesh(String phrase) throws Exception {
        String normalized = MeshProtocol.phrase(phrase);
        String scope = org.bouncycastle.util.encoders.Hex.toHexString(java.security.MessageDigest.getInstance("SHA-256")
                .digest((MeshProtocol.VERSION + "/catalog\n" + normalized).getBytes(StandardCharsets.UTF_8)));
        synchronized (network) {
            SyncJournal selected = meshJournal(scope);
            synchronized (this) {
                if (!selected.active()) selected.activate(hasMeshCatalog() ? new Inventory() : journal.inventory());
            }
            saveConfig(withSecret(settings.edit().putString("mode", "mesh").putString("label", "Локальная сеть")
                    .putString("activeMeshCatalog", scope).putBoolean("meshInitialized", true)
                    .remove("email"), normalized), selected);
            ensureMesh();
        }
    }

    private SyncJournal meshJournal(String scope) {
        return new SyncJournal(new java.io.File(new java.io.File(context.getFilesDir(), "local-networks"), scope), files);
    }

    private SharedPreferences.Editor withSecret(SharedPreferences.Editor editor, String secret) throws Exception {
        Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
        cipher.init(Cipher.ENCRYPT_MODE, secretKey());
        byte[] encrypted = cipher.doFinal(secret.getBytes(StandardCharsets.UTF_8));
        return editor.putString("secretIv", Base64.encodeToString(cipher.getIV(), Base64.NO_WRAP))
                .putString("secret", Base64.encodeToString(encrypted, Base64.NO_WRAP));
    }

    private void saveConfig(SharedPreferences.Editor editor, SyncJournal selected) throws IOException {
        synchronized (this) {
            if (!editor.putLong("lastSync", 0).commit()) throw new IOException("Не удалось сохранить подключение");
            stopMesh();
            if (journal != selected) {
                journal = selected;
                revision++;
            }
        }
        lastSync = 0;
        portalIssue = null;
        status = "";
        if (meshConnected()) cancelJobs();
        schedulePeriodic();
        scheduleUpload();
    }

    void disconnect() {
        synchronized (network) {
            settings.edit().remove("mode").remove("email").remove("secret").remove("secretIv")
                    .remove("label").remove("lastSync").apply();
            stopMesh();
            cancelJobs();
            lastSync = 0;
            portalIssue = null;
            status = "";
            notifyObserver();
        }
    }

    private void cancelJobs() {
        JobScheduler scheduler = context.getSystemService(JobScheduler.class);
        scheduler.cancel(SEND_JOB);
        scheduler.cancel(POLL_JOB);
    }

    void schedulePeriodic() {
        if (!connected() || meshConnected()) return;
        JobScheduler scheduler = context.getSystemService(JobScheduler.class);
        if (scheduler.getPendingJob(POLL_JOB) != null) return;
        scheduler.schedule(job(POLL_JOB).setPeriodic(15 * 60_000L).setPersisted(true).build());
    }

    private void scheduleUpload() {
        if (meshConnected()) return;
        JobScheduler scheduler = context.getSystemService(JobScheduler.class);
        if (scheduler.getPendingJob(SEND_JOB) != null) return;
        scheduler.schedule(job(SEND_JOB).setMinimumLatency(2_000).setPersisted(true).build());
    }

    private JobInfo.Builder job(int id) {
        return new JobInfo.Builder(id, new ComponentName(context, InventorySyncJob.class))
                .setRequiredNetworkType(JobInfo.NETWORK_TYPE_ANY);
    }

    synchronized void request() {
        if (!connected()) return;
        if (running) { rerun = true; return; }
        running = true;
        worker.execute(() -> {
            try { refresh(false); }
            catch (Exception ignored) { }
            finally {
                synchronized (this) {
                    running = false;
                    if (rerun) { rerun = false; request(); }
                }
            }
        });
    }

    void runJob(Runnable complete, Consumer<Boolean> failed) {
        worker.execute(() -> {
            try {
                refresh(true);
                complete.run();
            } catch (Exception error) {
                failed.accept(!(error instanceof AccessRequired) &&
                        !(error instanceof DocSpaceIssue && ((DocSpaceIssue) error).needsKey()));
            }
        });
    }

    void refresh(boolean force) throws Exception {
        synchronized (network) {
            if (meshConnected()) {
                refreshMesh(force);
                return;
            }
            if (!connected() || (!force && System.currentTimeMillis() - lastSync < 1_500)) return;
            status = "Синхронизация…";
            notifyObserver();
            if (settings.getString("mode", "").equals("docspace")) {
                DocSpace client = null;
                try {
                    client = new DocSpace(CloudStorage.Portal.portalAddress(portal()), portalAuthorization());
                    CloudStorage.Portal provider = new CloudStorage.Portal(client, pendingFolder());
                    synchronize(provider, provider.list());
                } catch (Exception error) {
                    throw recordIssue(client == null ? DocSpaceIssue.describe(DocSpaceIssue.Step.SETTINGS, error)
                            : client.issue(error));
                }
                return;
            }
            try {
                String token = driveToken();
                CloudStorage.Drive drive = new CloudStorage.Drive(token);
                try { synchronize(drive, drive.list()); }
                catch (CloudStorage.HttpError error) {
                    if (error.status != 401) throw error;
                    Tasks.await(Identity.getAuthorizationClient(context)
                            .clearToken(ClearTokenRequest.builder().setToken(token).build()), 15, TimeUnit.SECONDS);
                    CloudStorage.Drive retry = new CloudStorage.Drive(driveToken());
                    synchronize(retry, retry.list());
                }
            } catch (Exception error) {
                boolean login = error instanceof AccessRequired || error instanceof CloudStorage.HttpError
                        && ((CloudStorage.HttpError) error).status == 401;
                status = login ? "Нужно снова подключить аккаунт"
                        : error instanceof CloudStorage.HttpError && ((CloudStorage.HttpError) error).status == 403
                        ? "Хранилище отказало в доступе" : "Синхронизация прервана. Повторим автоматически";
                notifyObserver();
                if (login) throw new AccessRequired();
                throw error;
            }
        }
    }

    private void ensureMesh() throws Exception {
        if (mesh != null) return;
        synchronized (this) {
            if (!journal.active()) {
                journal.activate(files.load());
                revision++;
            }
        }
        String phrase = portalAuthorization();
        long generation;
        synchronized (this) { generation = meshGeneration; }
        mesh = new MeshNode(phrase, new MeshProtocol.Journal() {
            @Override public Set<String> ids() throws Exception {
                synchronized (SyncController.this) {
                    requireMesh(generation);
                    return journal.ids();
                }
            }

            @Override public byte[] read(String id) throws Exception {
                synchronized (SyncController.this) {
                    requireMesh(generation);
                    return java.nio.file.Files.readAllBytes(journal.payload(id).toPath());
                }
            }

            @Override public void accept(String id, byte[] payload) throws Exception {
                synchronized (SyncController.this) {
                    requireMesh(generation);
                    if (journal.contains(id)) return;
                    journal.accept(id, payload);
                    revision++;
                }
            }
        }, success -> meshFinished(generation, success));
        WifiManager wifi = context.getSystemService(WifiManager.class);
        if (wifi != null) {
            try {
                meshWifi = wifi.createMulticastLock("boxes-local-network");
                meshWifi.setReferenceCounted(false);
                meshWifi.acquire();
            } catch (RuntimeException unavailable) { meshWifi = null; }
        }
        status = "Ищем устройства с той же фразой";
        mesh.start();
        notifyObserver();
    }

    private void stopMesh() {
        synchronized (this) { meshGeneration++; meshExchanges = 0; notifyAll(); }
        if (mesh != null) { mesh.close(); mesh = null; }
        if (meshWifi != null) {
            if (meshWifi.isHeld()) meshWifi.release();
            meshWifi = null;
        }
    }

    private void requireMesh(long generation) throws IOException {
        if (meshGeneration != generation || !meshConnected()) throw new IOException("Локальная сеть отключена");
    }

    private synchronized void meshFinished(long generation, boolean success) {
        if (meshGeneration != generation || !meshConnected()) return;
        if (success) {
            lastSync = System.currentTimeMillis();
            settings.edit().putLong("lastSync", lastSync).apply();
            status = "Обмен в локальной сети завершён";
            meshExchanges++;
            notifyAll();
        }
        notifyObserver();
    }

    private void refreshMesh(boolean waitForPeer) throws Exception {
        try {
            ensureMesh();
            mesh.poke();
            if (!waitForPeer) return;
            long until = System.nanoTime() + TimeUnit.SECONDS.toNanos(8);
            synchronized (this) {
                long before = meshExchanges;
                while (meshExchanges == before) {
                    long remaining = until - System.nanoTime();
                    if (remaining <= 0) break;
                    TimeUnit.NANOSECONDS.timedWait(this, remaining);
                }
            }
        } catch (Exception error) {
            status = error instanceof AccessRequired ? "Введите фразу сети повторно" : "Локальная сеть недоступна";
            notifyObserver();
            throw error;
        }
    }

    private void synchronize(CloudStorage storage, Map<String, String> remote) throws Exception {
        DocSpace client = storage instanceof CloudStorage.Portal ? ((CloudStorage.Portal) storage).client : null;
        if (client != null) client.begin(DocSpaceIssue.Step.LOCAL);
        for (Map.Entry<String, String> entry : remote.entrySet()) {
            synchronized (this) { if (journal.contains(entry.getKey())) continue; }
            byte[] data = storage.download(entry.getValue());
            if (client != null) client.begin(DocSpaceIssue.Step.LOCAL);
            synchronized (this) {
                journal.accept(entry.getKey(), data);
                revision++;
            }
        }
        synchronized (this) {
            if (!journal.active()) {
                journal.activate(files.load());
                revision++;
            }
        }
        Set<String> local;
        synchronized (this) { local = journal.ids(); }
        for (String id : local) {
            if (!remote.containsKey(id)) {
                if (client != null) client.begin(DocSpaceIssue.Step.LOCAL);
                storage.upload(SyncJournal.filename(id), journal.payload(id));
            }
        }
        portalIssue = null;
        lastSync = System.currentTimeMillis();
        settings.edit().putLong("lastSync", lastSync).apply();
        status = "Копия актуальна";
        notifyObserver();
    }

    static AuthorizationRequest googleRequest(String email) {
        AuthorizationRequest.Builder builder = AuthorizationRequest.builder()
                .setRequestedScopes(Collections.singletonList(new Scope(DRIVE_SCOPE)));
        if (!email.isEmpty()) builder.setAccount(new Account(email, "com.google"));
        return builder.build();
    }

    private String driveToken() throws Exception {
        String email = settings.getString("email", "");
        AuthorizationResult result = Tasks.await(Identity.getAuthorizationClient(context).authorize(googleRequest(email)),
                20, TimeUnit.SECONDS);
        if (result.hasResolution() || result.getAccessToken() == null) throw new AccessRequired();
        return result.getAccessToken();
    }

    private String portalAuthorization() throws Exception {
        try {
            Cipher cipher = Cipher.getInstance("AES/GCM/NoPadding");
            cipher.init(Cipher.DECRYPT_MODE, secretKey(),
                    new GCMParameterSpec(128, Base64.decode(settings.getString("secretIv", ""), Base64.NO_WRAP)));
            return new String(cipher.doFinal(Base64.decode(settings.getString("secret", ""), Base64.NO_WRAP)),
                    StandardCharsets.UTF_8);
        } catch (Exception error) { throw new AccessRequired(); }
    }

    private static SecretKey secretKey() throws Exception {
        KeyStore keys = KeyStore.getInstance("AndroidKeyStore");
        keys.load(null);
        if (keys.containsAlias(KEY)) return (SecretKey) keys.getKey(KEY, null);
        KeyGenerator generator = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, "AndroidKeyStore");
        generator.init(new KeyGenParameterSpec.Builder(KEY, KeyProperties.PURPOSE_ENCRYPT | KeyProperties.PURPOSE_DECRYPT)
                .setBlockModes(KeyProperties.BLOCK_MODE_GCM).setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE).build());
        return generator.generateKey();
    }

    private void notifyObserver() {
        main.post(() -> {
            Runnable current = observer;
            if (current != null) current.run();
        });
    }

    static final class AccessRequired extends IOException { }
}
