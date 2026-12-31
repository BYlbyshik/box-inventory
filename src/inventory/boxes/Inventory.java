package inventory.boxes;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Objects;
import java.util.Set;
import java.util.UUID;
import java.util.regex.Pattern;

final class Inventory {
    static final int NAME_LIMIT = 100;
    static final int PLACE_LIMIT = 120;
    static final int QUANTITY_LIMIT = 999_999;
    private static final Pattern ID = Pattern.compile("[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}");
    final List<Box> boxes = new ArrayList<>();
    // In-memory snapshot version. Never persisted, exported or shared with peers.
    long revision;

    static String newId() { return UUID.randomUUID().toString(); }
    static boolean isId(String id) { return id != null && ID.matcher(id).matches(); }

    Box find(String id) {
        for (Box box : boxes) if (box.id.equals(id)) return box;
        return null;
    }

    void removeBox(Box expected) {
        Box current = find(expected.id);
        if (current == null) throw new IllegalStateException("Коробка уже удалена.");
        if (!current.sameContents(expected)) {
            throw new IllegalStateException("Коробка изменилась. Проверьте содержимое и подтвердите удаление заново.");
        }
        boxes.remove(current);
    }

    Set<String> photos() {
        Set<String> photos = new HashSet<>();
        for (Box box : boxes) for (Item item : box.items) if (item.photo != null) photos.add(item.photo);
        return photos;
    }

    JSONObject encode() throws JSONException {
        JSONArray catalog = new JSONArray();
        for (Box box : boxes) {
            JSONArray items = new JSONArray();
            for (Item item : box.items) {
                items.put(new JSONObject().put("id", item.id).put("name", item.name)
                        .put("quantity", item.quantity).put("photo", item.photo));
            }
            catalog.put(new JSONObject().put("id", box.id).put("name", box.name)
                    .put("place", box.place).put("items", items));
        }
        return new JSONObject().put("version", 1).put("boxes", catalog);
    }

    static Inventory decode(JSONObject json) throws JSONException {
        if (json.getInt("version") != 1) throw new JSONException("Версия архива не поддерживается");
        Inventory inventory = new Inventory();
        Set<String> ids = new HashSet<>();
        JSONArray boxes = json.getJSONArray("boxes");
        for (int i = 0; i < boxes.length(); i++) {
            JSONObject rawBox = boxes.getJSONObject(i);
            Box box = new Box(requiredId(rawBox, ids), name(rawBox), rawBox.getString("place"));
            if (box.place.length() > PLACE_LIMIT) throw new JSONException("Слишком длинное название места");
            JSONArray items = rawBox.getJSONArray("items");
            for (int j = 0; j < items.length(); j++) {
                JSONObject rawItem = items.getJSONObject(j);
                int quantity = rawItem.getInt("quantity");
                String photo = rawItem.isNull("photo") ? null : rawItem.getString("photo");
                if (quantity < 1 || quantity > QUANTITY_LIMIT || (photo != null && !isId(photo))) {
                    throw new JSONException("Некорректная запись о предмете");
                }
                box.items.add(new Item(requiredId(rawItem, ids), name(rawItem), quantity, photo));
            }
            inventory.boxes.add(box);
        }
        return inventory;
    }

    private static String name(JSONObject value) throws JSONException {
        String name = value.getString("name");
        if (name.trim().isEmpty() || name.length() > NAME_LIMIT) throw new JSONException("Некорректное название");
        return name;
    }

    private static String requiredId(JSONObject value, Set<String> ids) throws JSONException {
        String id = value.getString("id");
        if (!isId(id) || !ids.add(id)) throw new JSONException("Некорректный или повторяющийся ID");
        return id;
    }

    static final class Box {
        final String id;
        String name;
        String place;
        final List<Item> items = new ArrayList<>();

        Box(String id, String name, String place) {
            this.id = id;
            this.name = name;
            this.place = place;
        }

        Item find(String id) {
            for (Item item : items) if (item.id.equals(id)) return item;
            return null;
        }

        private boolean sameContents(Box other) {
            if (!name.equals(other.name) || !place.equals(other.place) || items.size() != other.items.size()) return false;
            for (int i = 0; i < items.size(); i++) {
                Item a = items.get(i), b = other.items.get(i);
                if (!a.id.equals(b.id) || !a.name.equals(b.name) || a.quantity != b.quantity
                        || !Objects.equals(a.photo, b.photo)) return false;
            }
            return true;
        }
    }

    static final class Item {
        final String id;
        final String name;
        final int quantity;
        String photo;

        Item(String id, String name, int quantity, String photo) {
            this.id = id;
            this.name = name;
            this.quantity = quantity;
            this.photo = photo;
        }
    }
}
