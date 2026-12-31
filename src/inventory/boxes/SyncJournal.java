package inventory.boxes;

import android.graphics.BitmapFactory;
import android.util.AtomicFile;
import android.util.Base64;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.Comparator;
import java.util.HashMap;
import java.util.HashSet;
import java.util.LinkedHashMap;
import java.util.List;
import java.util.Map;
import java.util.Set;

final class SyncJournal {
    static final int RECORD_LIMIT = 7 * 1024 * 1024;
    private static final String PREFIX = "boxinv-sync-v1-";
    private static final String EXTENSION = ".bin";
    private final File folder;
    private final File ready;
    private final InventoryFiles files;
    private final Map<String, Record> records = new HashMap<>();
    private long clock;
    private boolean loaded;
    private Projection cached;

    SyncJournal(File appFiles, InventoryFiles files) {
        folder = new File(appFiles, "sync-journal");
        ready = new File(folder, "ready");
        this.files = files;
    }

    boolean active() { return ready.isFile(); }

    static String filename(String id) { return PREFIX + id + EXTENSION; }

    static String idFromName(String name) {
        if (!name.startsWith(PREFIX) || !name.endsWith(EXTENSION)) return null;
        String id = name.substring(PREFIX.length(), name.length() - EXTENSION.length());
        return Inventory.isId(id) ? id : null;
    }

    private void load() throws Exception {
        if (loaded) return;
        if (!folder.isDirectory() && !folder.mkdirs()) throw new IOException("Хранилище синхронизации недоступно");
        File[] entries = folder.listFiles();
        if (entries == null) throw new IOException("Не удалось открыть журнал синхронизации");
        for (File entry : entries) {
            String id = idFromName(entry.getName());
            if (id != null) index(id, read(entry));
        }
        loaded = true;
    }

    Set<String> ids() throws Exception { load(); return new HashSet<>(records.keySet()); }
    boolean contains(String id) throws Exception { load(); return records.containsKey(id); }

    File payload(String id) { return new File(folder, filename(id)); }

    void accept(String id, byte[] raw) throws Exception {
        load();
        if (records.containsKey(id)) return;
        if (raw.length > RECORD_LIMIT) throw new IOException("Изменение слишком большое");
        JSONObject data = new JSONObject(new String(raw, StandardCharsets.UTF_8));
        Record record = parse(id, data);
        AtomicFile destination = new AtomicFile(payload(id));
        FileOutputStream output = destination.startWrite();
        try {
            output.write(raw);
            output.getFD().sync();
            destination.finishWrite(output);
        } catch (Exception error) {
            destination.failWrite(output);
            throw error;
        }
        index(record);
    }

    Inventory inventory() throws Exception {
        if (!active()) return files.load();
        Inventory inventory = project().inventory();
        materializePhotos(inventory);
        return inventory;
    }

    void activate(Inventory local) throws Exception {
        if (active()) return;
        Projection projection = project();
        for (Inventory.Box box : local.boxes) {
            if (projection.deleted.contains(box.id)) continue;
            if (!projection.boxes.containsKey(box.id)) append(Inventory.newId(), boxEvent(box).put("seed", true));
            for (Inventory.Item item : box.items) {
                if (!projection.items.containsKey(item.id)) append(Inventory.newId(), itemEvent(box.id, null, item).put("seed", true));
            }
        }
        if (!ready.createNewFile() && !ready.isFile()) throw new IOException("Не удалось активировать синхронизацию");
    }

    void update(Inventory before, Inventory after) throws Exception {
        for (Inventory.Box old : before.boxes) {
            if (after.find(old.id) == null) {
                // Older v1 readers require name and place on every box event.
                append(Inventory.newId(), new JSONObject().put("box", old.id).put("deleted", true)
                        .put("name", "Коробка удалена").put("place", ""));
            }
        }
        for (Inventory.Box current : after.boxes) {
            Inventory.Box previous = before.find(current.id);
            if (previous == null || !current.name.equals(previous.name) || !current.place.equals(previous.place)) {
                append(Inventory.newId(), boxEvent(current));
            }
            if (previous == null) continue;
            for (Inventory.Item item : current.items) {
                Inventory.Item old = previous.find(item.id);
                JSONObject event = itemEvent(current.id, old, item);
                if (event.length() > 2) append(Inventory.newId(), event);
            }
            for (Inventory.Item old : previous.items) {
                if (current.find(old.id) == null) {
                    append(Inventory.newId(), new JSONObject().put("box", current.id)
                            .put("item", old.id).put("delta", -old.quantity));
                }
            }
        }
    }

    private void append(String id, JSONObject event) throws Exception {
        if (clock >= Long.MAX_VALUE - 1) throw new IOException("Исчерпан номер редакции");
        JSONObject data = new JSONObject().put("version", 1).put("id", id).put("clock", clock + 1).put("event", event);
        accept(id, data.toString().getBytes(StandardCharsets.UTF_8));
    }

    private static JSONObject boxEvent(Inventory.Box box) throws JSONException {
        return new JSONObject().put("box", box.id).put("name", box.name).put("place", box.place);
    }

    private JSONObject itemEvent(String box, Inventory.Item previous, Inventory.Item item) throws Exception {
        JSONObject event = new JSONObject().put("box", box).put("item", item.id);
        if (previous == null || !item.name.equals(previous.name)) event.put("name", item.name);
        int delta = item.quantity - (previous == null ? 0 : previous.quantity);
        if (delta != 0) event.put("delta", delta);
        String oldPhoto = previous == null ? null : previous.photo;
        if (!java.util.Objects.equals(item.photo, oldPhoto)) {
            event.put("photo", item.photo == null ? "" : item.photo);
            if (item.photo != null) {
                ByteArrayOutputStream image = new ByteArrayOutputStream();
                try (InputStream source = new FileInputStream(files.photo(item.photo))) {
                    InventoryFiles.transfer(source, image, 4 * 1024 * 1024);
                }
                event.put("image", Base64.encodeToString(image.toByteArray(), Base64.NO_WRAP));
            }
        }
        return event;
    }

    private void index(String id, JSONObject data) throws Exception { index(parse(id, data)); }

    private void index(Record record) {
        records.put(record.id, record);
        clock = Math.max(clock, record.clock);
        cached = null;
    }

    private static Record parse(String id, JSONObject data) throws Exception {
        if (!Inventory.isId(id) || data.getInt("version") != 1 || !id.equals(data.getString("id"))) {
            throw new IOException("Некорректный файл синхронизации");
        }
        long clock = data.getLong("clock");
        JSONObject event = data.getJSONObject("event");
        if (clock < 1 || !Inventory.isId(event.getString("box"))) throw new IOException("Некорректная запись синхронизации");
        if (event.has("deleted") && (!Boolean.TRUE.equals(event.opt("deleted")) || event.length() != 4
                || !(event.opt("name") instanceof String) || !(event.opt("place") instanceof String))) {
            throw new IOException("Некорректная запись удаления коробки");
        }
        if (event.has("item")) {
            if (!Inventory.isId(event.getString("item"))) throw new IOException("Некорректный ID предмета");
            if (event.has("delta")) {
                int delta = event.getInt("delta");
                if (delta < -Inventory.QUANTITY_LIMIT || delta > Inventory.QUANTITY_LIMIT) throw new IOException("Некорректное количество");
            }
            if (event.has("photo") && !event.getString("photo").isEmpty()) {
                if (!Inventory.isId(event.getString("photo"))) throw new IOException("Некорректный ID фотографии");
                validateImage(event.getString("image"));
            }
            event.remove("image");
        } else if (event.getString("place").length() > Inventory.PLACE_LIMIT || !event.has("name")) {
            throw new IOException("Некорректное место хранения");
        }
        if (event.has("name")) {
            String name = event.getString("name");
            if (name.trim().isEmpty() || name.length() > Inventory.NAME_LIMIT) throw new IOException("Некорректное название");
        }
        return new Record(id, clock, event);
    }

    private static byte[] validateImage(String encoded) throws IOException {
        byte[] image = Base64.decode(encoded, Base64.NO_WRAP);
        if (image.length == 0 || image.length > 4 * 1024 * 1024) throw new IOException("Некорректный размер фотографии");
        BitmapFactory.Options size = new BitmapFactory.Options();
        size.inJustDecodeBounds = true;
        BitmapFactory.decodeByteArray(image, 0, image.length, size);
        if (!"image/jpeg".equals(size.outMimeType) || size.outWidth < 1 || size.outHeight < 1
                || size.outWidth > 4096 || size.outHeight > 4096) throw new IOException("Некорректная фотография");
        return image;
    }

    private JSONObject read(File file) throws Exception {
        ByteArrayOutputStream bytes = new ByteArrayOutputStream();
        try (InputStream input = new AtomicFile(file).openRead()) {
            InventoryFiles.transfer(input, bytes, RECORD_LIMIT);
        }
        return new JSONObject(bytes.toString("UTF-8"));
    }

    private Projection project() throws Exception {
        load();
        if (cached != null) return cached;
        List<Record> ordered = new ArrayList<>(records.values());
        ordered.sort(Comparator.comparingLong((Record record) -> record.clock).thenComparing(record -> record.id));
        Projection projection = new Projection();
        for (Record record : ordered) projection.apply(record);
        cached = projection;
        return projection;
    }

    private void materializePhotos(Inventory inventory) throws Exception {
        for (String id : inventory.photos()) {
            File photo = files.photo(id);
            if (photo.isFile() && photo.length() > 0) continue;
            Record source = cached.photos.get(id);
            if (source == null) throw new IOException("Фотография отсутствует в журнале");
            byte[] data = validateImage(read(payload(source.id)).getJSONObject("event").getString("image"));
            File directory = photo.getParentFile();
            if (!directory.isDirectory() && !directory.mkdirs()) throw new IOException("Нет папки для фотографий");
            AtomicFile destination = new AtomicFile(photo);
            FileOutputStream output = destination.startWrite();
            try {
                output.write(data);
                output.getFD().sync();
                destination.finishWrite(output);
            } catch (Exception error) {
                destination.failWrite(output);
                throw error;
            }
        }
    }

    private static final class Record {
        final String id;
        final long clock;
        final JSONObject event;

        Record(String id, long clock, JSONObject event) {
            this.id = id;
            this.clock = clock;
            this.event = event;
        }
    }

    private static final class ItemState {
        final String box;
        final String id;
        String name;
        long quantity;
        String photo;

        ItemState(String box, String id) {
            this.box = box;
            this.id = id;
        }
    }

    private static final class Projection {
        final Set<String> deleted = new HashSet<>();
        final Map<String, Inventory.Box> boxes = new LinkedHashMap<>();
        final Map<String, ItemState> items = new LinkedHashMap<>();
        final Map<String, Record> photos = new HashMap<>();

        void apply(Record record) throws JSONException {
            JSONObject event = record.event;
            String boxId = event.getString("box");
            // A box ID is never reused. Late offline edits must not restore it.
            if (event.has("deleted")) {
                deleted.add(boxId);
                boxes.remove(boxId);
                return;
            }
            if (deleted.contains(boxId)) return;
            if (!event.has("item")) {
                Inventory.Box box = boxes.get(boxId);
                String name = event.getString("name");
                String place = event.getString("place");
                if (box == null) boxes.put(boxId, new Inventory.Box(boxId, name, place));
                else if (!event.optBoolean("seed", false)) { box.name = name; box.place = place; }
                return;
            }
            String itemId = event.getString("item");
            ItemState item = items.get(itemId);
            if (item == null) {
                item = new ItemState(boxId, itemId);
                items.put(itemId, item);
            }
            if (event.optBoolean("seed", false) && item.name != null) return;
            if (event.has("name")) item.name = event.getString("name");
            item.quantity += event.optInt("delta", 0);
            if (event.has("photo")) {
                String photo = event.getString("photo");
                item.photo = photo.isEmpty() ? null : photo;
                if (item.photo != null) photos.put(item.photo, record);
            }
        }

        Inventory inventory() {
            Inventory result = new Inventory();
            Map<String, Inventory.Box> visible = new HashMap<>();
            for (Inventory.Box state : boxes.values()) {
                Inventory.Box box = new Inventory.Box(state.id, state.name, state.place);
                result.boxes.add(0, box);
                visible.put(box.id, box);
            }
            for (ItemState item : items.values()) {
                Inventory.Box box = visible.get(item.box);
                if (box != null && item.quantity > 0 && item.name != null) {
                    int amount = (int) Math.min(item.quantity, Inventory.QUANTITY_LIMIT);
                    box.items.add(0, new Inventory.Item(item.id, item.name, amount, item.photo));
                }
            }
            return result;
        }
    }
}
