package inventory.boxes;

import android.graphics.Bitmap;
import org.json.JSONObject;

import java.io.File;
import java.io.FileOutputStream;
import java.io.IOException;
import java.nio.charset.StandardCharsets;
import java.nio.file.Files;
import java.util.Set;
import java.util.zip.ZipFile;

public final class DeletionChecks {
    public static void main(String[] args) throws Exception {
        File root = Files.createTempDirectory(new File("/data/local/tmp").toPath(), "boxes-delete-").toFile();
        try {
            run(root);
            System.out.println("OK  Android box deletion, stale confirmation, photos, replay and restart");
        } finally {
            cleanup(root);
        }
    }

    private static void run(File root) throws Exception {
        InventoryFiles files = new InventoryFiles(root);
        String photo = Inventory.newId();
        check(files.photo(photo).getParentFile().mkdirs(), "photo directory");
        try (FileOutputStream stream = new FileOutputStream(files.photo(photo))) {
            Bitmap image = Bitmap.createBitmap(8, 8, Bitmap.Config.ARGB_8888);
            check(image.compress(Bitmap.CompressFormat.JPEG, 85, stream), "test JPEG");
            image.recycle();
        }
        Inventory before = new Inventory();
        Inventory.Box box = new Inventory.Box(Inventory.newId(), "Кабели", "Полка 1");
        Inventory.Box other = new Inventory.Box(Inventory.newId(), box.name, box.place);
        box.items.add(new Inventory.Item(Inventory.newId(), "USB", 3, photo));
        before.boxes.add(box);
        before.boxes.add(other);
        files.save(before);
        Inventory after = files.load();
        after.find(box.id).items.get(0).photo = null;
        try {
            after.removeBox(box);
            throw new AssertionError("stale confirmation accepted");
        } catch (IllegalStateException expected) { }
        check(after.boxes.size() == 2, "stale confirmation removed data");
        after = files.load();
        after.removeBox(box);
        check(after.find(box.id) == null && after.find(other.id) != null, "remove by ID");

        SyncJournal journal = new SyncJournal(root, files);
        journal.activate(before);
        check(journal.inventory().photos().contains(photo), "photo initially visible");
        Set<String> initial = journal.ids();
        journal.update(before, after);
        Set<String> sent = journal.ids();
        sent.removeAll(initial);
        check(sent.size() == 1, "one deletion event per box");
        String marker = sent.iterator().next();
        byte[] raw = Files.readAllBytes(journal.payload(marker).toPath());
        JSONObject event = new JSONObject(new String(raw, StandardCharsets.UTF_8)).getJSONObject("event");
        check(event.getString("box").equals(box.id) && Boolean.TRUE.equals(event.get("deleted"))
                && !event.getString("name").isEmpty() && event.getString("place").isEmpty(), "v1 marker");

        File peerRoot = new File(root, "peer");
        InventoryFiles peerFiles = new InventoryFiles(peerRoot);
        SyncJournal peer = new SyncJournal(peerRoot, peerFiles);
        peer.accept(marker, raw);
        peer.accept(marker, raw);
        peer.activate(before);
        check(peer.ids().size() == 2, "no reseeding of deleted box or item");
        for (String id : initial) peer.accept(id, Files.readAllBytes(journal.payload(id).toPath()));
        accept(peer, new JSONObject().put("box", box.id).put("name", "Поздняя правка").put("place", "A"));
        accept(peer, new JSONObject().put("box", box.id).put("item", box.items.get(0).id).put("delta", 1));
        for (SyncJournal device : new SyncJournal[] { journal, peer, new SyncJournal(peerRoot, peerFiles) }) {
            Inventory visible = device.inventory();
            check(visible.find(box.id) == null && visible.find(other.id) != null && visible.boxes.size() == 1
                    && visible.photos().isEmpty(), "deletion wins regardless of delivery order");
        }
        for (Object bad : new Object[] { "true", false, JSONObject.NULL, 1 }) {
            reject(peer, new JSONObject(event.toString()).put("deleted", bad));
        }
        reject(peer, new JSONObject(event.toString()).put("item", box.items.get(0).id));
        reject(peer, new JSONObject(event.toString()).put("seed", true));
        File backup = new File(root, "after.zip");
        files.writeBackup(journal.inventory(), backup);
        try (ZipFile zip = new ZipFile(backup)) {
            check(zip.size() == 1 && zip.getEntry("inventory.json") != null, "deleted photo exported");
        }
        Inventory empty = journal.inventory();
        empty.removeBox(other);
        journal.update(after, empty);
        check(new SyncJournal(root, files).inventory().boxes.isEmpty(), "empty box deletion");
        files.save(after);
        files.sweep(after);
        check(files.load().find(box.id) == null && !files.photo(photo).exists(), "local persistence and cleanup");
    }

    private static void accept(SyncJournal peer, JSONObject event) throws Exception {
        String id = Inventory.newId();
        JSONObject record = new JSONObject().put("version", 1).put("id", id).put("clock", 100).put("event", event);
        peer.accept(id, record.toString().getBytes(StandardCharsets.UTF_8));
    }

    private static void reject(SyncJournal peer, JSONObject event) throws Exception {
        try {
            accept(peer, event);
            throw new AssertionError("invalid deletion accepted");
        } catch (IOException expected) { }
    }

    private static void check(boolean condition, String reason) {
        if (!condition) throw new AssertionError(reason);
    }

    private static void cleanup(File file) {
        File[] children = file.listFiles();
        if (children != null) for (File child : children) cleanup(child);
        file.delete();
    }
}
