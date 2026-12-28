package inventory.boxes;

import java.io.IOException;
import java.text.Normalizer;
import java.util.List;

/** Path names are never interpolated into URLs. Only validated folder IDs go over the wire. */
final class DocSpacePath {
    static final String DEFAULT = "Коробки";
    static final int MAX_LENGTH = 512;

    static final class Problem extends IOException {
        Problem(String message) { super(message); }
    }

    static final class Conflict extends IOException {
        Conflict(IOException cause) { super(cause); }
    }

    static final class Child {
        final String id, title;
        Child(String id, String title) { this.id = id; this.title = title; }
    }

    interface Folders {
        String myDocuments() throws Exception;
        List<Child> children(String parent) throws Exception;
        String create(String parent, String title) throws Exception;
    }

    static String authorization(String input) {
        String key = input.trim();
        if (key.regionMatches(true, 0, "Bearer ", 0, 7)) key = key.substring(7).trim();
        if (key.isEmpty() || key.equalsIgnoreCase("Bearer") || !key.matches("[!-~]+")) {
            throw new IllegalArgumentException("Вставьте API-ключ DocSpace без пробелов.");
        }
        return "Bearer " + key;
    }

    static String numericId(String id) {
        if (!id.matches("[1-9][0-9]{0,9}") || Long.parseLong(id) > Integer.MAX_VALUE) {
            throw new IllegalArgumentException("Укажите положительный числовой ID без ведущих нулей.");
        }
        return id;
    }

    private static String normalize(String title) {
        return Normalizer.normalize(title, Normalizer.Form.NFC);
    }

    static String parse(String input) {
        if (input.length() > MAX_LENGTH || input.matches("(?s).*\\p{Cc}.*")) {
            throw new IllegalArgumentException("Путь к папке должен быть одной строкой до 512 символов.");
        }
        String path = input.trim().replace('\\', '/');
        if (path.isEmpty()) return DEFAULT;
        String[] parts = path.split("/", -1);
        if (parts.length > 16) {
            throw new IllegalArgumentException("Укажите путь до 512 символов и 16 уровней.");
        }
        for (int i = 0; i < parts.length; i++) {
            String name = normalize(parts[i].trim());
            if (name.isEmpty() || name.equals(".") || name.equals("..") || name.length() > 165
                    || name.matches("(?s).*[:*?\"<>|].*")) {
                throw new IllegalArgumentException("Проверьте названия папок. Пример — Склад/Коробки.");
            }
            parts[i] = name;
        }
        if (parts[0].matches("[0-9]+")) numericId(parts[0]);
        return String.join("/", parts);
    }

    private static String find(List<Child> children, String name) throws Problem {
        String found = null;
        for (Child child : children) {
            if (!normalize(child.title).equalsIgnoreCase(name)) continue;
            if (found != null) {
                throw new Problem("Есть одноимённые папки. Укажите числовой ID нужной папки.");
            }
            found = numericId(child.id);
        }
        return found;
    }

    static String resolve(String input, Folders api) throws Exception {
        return resolve(input, api, true);
    }

    /** A missing path is a normal result during a read-only connection check. */
    static String resolve(String input, Folders api, boolean createMissing) throws Exception {
        String[] parts = parse(input).split("/");
        boolean byId = parts[0].matches("[0-9]+");
        String parent = byId ? parts[0] : numericId(api.myDocuments());
        for (int i = byId ? 1 : 0; i < parts.length; i++) {
            String name = parts[i];
            String id = find(api.children(parent), name);
            if (id == null) {
                if (!createMissing) return null;
                String created;
                try {
                    created = numericId(api.create(parent, name));
                } catch (Conflict conflict) {
                    id = find(api.children(parent), name);
                    if (id == null) throw conflict;
                    parent = id;
                    continue;
                }
                // DocSpace permits duplicate titles. A concurrent setup must not fork a database.
                id = find(api.children(parent), name);
                if (!created.equals(id)) {
                    throw new Problem("Не удалось подтвердить папку. Проверьте её ID в DocSpace.");
                }
            }
            parent = id;
        }
        return parent;
    }
}
