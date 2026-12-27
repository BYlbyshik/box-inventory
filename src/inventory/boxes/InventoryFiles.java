package inventory.boxes;

import android.content.ContentResolver;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.ImageDecoder;
import android.net.Uri;
import android.util.AtomicFile;

import org.json.JSONObject;

import java.io.ByteArrayOutputStream;
import java.io.File;
import java.io.FileInputStream;
import java.io.FileOutputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.nio.charset.StandardCharsets;
import java.util.HashMap;
import java.util.Map;
import java.util.Set;
import java.util.zip.ZipEntry;
import java.util.zip.ZipInputStream;
import java.util.zip.ZipOutputStream;

final class InventoryFiles {
    static final String ZIP = "application/zip";
    static final int MAX_ARCHIVE = 256 * 1024 * 1024;
    private static final int MAX_INDEX = 8 * 1024 * 1024;
    private static final int MAX_PHOTO = 4 * 1024 * 1024;
    private static final String INDEX = "inventory.json";
    private final AtomicFile index;
    private final File photos;

    InventoryFiles(File folder) {
        index = new AtomicFile(new File(folder, INDEX));
        photos = new File(folder, "photos");
    }

    Inventory load() throws Exception {
        if (!index.getBaseFile().exists() && !new File(index.getBaseFile().getPath() + ".bak").exists()) {
            return new Inventory();
        }
        try (InputStream input = index.openRead()) { return readInventory(input); }
    }

    void save(Inventory inventory) throws Exception {
        byte[] data = inventory.encode().toString().getBytes(StandardCharsets.UTF_8);
        if (data.length > MAX_INDEX) throw new IOException("Слишком много записей");
        FileOutputStream output = index.startWrite();
        try {
            output.write(data);
            output.getFD().sync();
            index.finishWrite(output);
        } catch (Exception error) {
            index.failWrite(output);
            throw error;
        }
    }

    File photo(String id) { return new File(photos, id + ".jpg"); }

    String addPhoto(ContentResolver resolver, Uri uri) throws IOException {
        Bitmap bitmap = ImageDecoder.decodeBitmap(ImageDecoder.createSource(resolver, uri),
                (decoder, info, source) -> {
                    int largest = Math.max(info.getSize().getWidth(), info.getSize().getHeight());
                    int sample = Math.max(1, (int) Math.ceil(largest / 1440.0));
                    decoder.setTargetSampleSize(sample);
                    decoder.setAllocator(ImageDecoder.ALLOCATOR_SOFTWARE);
                });
        String id = Inventory.newId();
        File file = photo(id);
        try {
            makePhotoFolder();
            try (FileOutputStream output = new FileOutputStream(file)) {
                if (!bitmap.compress(Bitmap.CompressFormat.JPEG, 85, output)) {
                    throw new IOException("Не удалось сохранить фотографию");
                }
                output.getFD().sync();
            }
            if (file.length() > MAX_PHOTO) throw new IOException("Фотография слишком большая");
            return id;
        } catch (IOException error) {
            file.delete();
            throw error;
        } finally {
            bitmap.recycle();
        }
    }

    void sweep(Inventory inventory) {
        Set<String> used = inventory.photos();
        File[] files = photos.listFiles();
        if (files == null) return;
        for (File file : files) {
            String name = file.getName();
            if (name.endsWith(".jpg") && !used.contains(name.substring(0, name.length() - 4))) file.delete();
        }
    }

    void writeBackup(Inventory inventory, File destination) throws Exception {
        try (ZipOutputStream zip = new ZipOutputStream(new FileOutputStream(destination))) {
            byte[] data = inventory.encode().toString().getBytes(StandardCharsets.UTF_8);
            long total = data.length;
            zip.putNextEntry(new ZipEntry(INDEX));
            zip.write(data);
            zip.closeEntry();
            for (String id : inventory.photos()) {
                File file = photo(id);
                total += file.length();
                if (total > MAX_ARCHIVE) throw new IOException("Архив превышает 256 МБ");
                zip.putNextEntry(new ZipEntry("photos/" + id + ".jpg"));
                try (FileInputStream input = new FileInputStream(file)) { transfer(input, zip, MAX_PHOTO); }
                zip.closeEntry();
            }
        } catch (Exception error) {
            destination.delete();
            throw error;
        }
    }

    Inventory restore(InputStream archive) throws Exception {
        if (archive == null) throw new IOException("Не удалось открыть архив");
        Inventory restored = null;
        Map<String, String> importedPhotos = new HashMap<>();
        long total = 0;
        boolean committed = false;
        try (ZipInputStream zip = new ZipInputStream(archive)) {
            ZipEntry entry;
            while ((entry = zip.getNextEntry()) != null) {
                String name = entry.getName();
                if (name.equals(INDEX) && restored == null) {
                    ByteArrayOutputStream data = new ByteArrayOutputStream();
                    total += transfer(zip, data, MAX_INDEX);
                    restored = Inventory.decode(new JSONObject(data.toString("UTF-8")));
                } else if (name.startsWith("photos/") && name.endsWith(".jpg")) {
                    String oldId = name.substring(7, name.length() - 4);
                    if (!Inventory.isId(oldId) || importedPhotos.containsKey(oldId)) {
                        throw new IOException("Недопустимая запись в архиве");
                    }
                    makePhotoFolder();
                    String newId = Inventory.newId();
                    importedPhotos.put(oldId, newId);
                    File file = photo(newId);
                    try (FileOutputStream output = new FileOutputStream(file)) {
                        total += transfer(zip, output, MAX_PHOTO);
                        output.getFD().sync();
                    }
                    BitmapFactory.Options size = new BitmapFactory.Options();
                    size.inJustDecodeBounds = true;
                    BitmapFactory.decodeFile(file.getPath(), size);
                    if (!"image/jpeg".equals(size.outMimeType) || size.outWidth < 1 || size.outHeight < 1
                            || size.outWidth > 4096 || size.outHeight > 4096) {
                        throw new IOException("Некорректная фотография в архиве");
                    }
                } else {
                    throw new IOException("Неизвестный формат архива");
                }
                if (total > MAX_ARCHIVE) throw new IOException("Архив превышает 256 МБ");
                zip.closeEntry();
            }
            if (restored == null || !restored.photos().equals(importedPhotos.keySet())) {
                throw new IOException("В архиве отсутствуют данные или фотографии");
            }
            for (Inventory.Box box : restored.boxes) {
                for (Inventory.Item item : box.items) {
                    if (item.photo != null) item.photo = importedPhotos.get(item.photo);
                }
            }
            save(restored);
            committed = true;
            return restored;
        } finally {
            if (!committed) for (String id : importedPhotos.values()) photo(id).delete();
        }
    }

    private void makePhotoFolder() throws IOException {
        if (!photos.isDirectory() && !photos.mkdirs()) throw new IOException("Нет папки для фотографий");
    }

    private static Inventory readInventory(InputStream input) throws Exception {
        ByteArrayOutputStream data = new ByteArrayOutputStream();
        transfer(input, data, MAX_INDEX);
        return Inventory.decode(new JSONObject(data.toString("UTF-8")));
    }

    static long transfer(InputStream input, OutputStream output, long limit) throws IOException {
        byte[] buffer = new byte[32 * 1024];
        long total = 0;
        int count;
        while ((count = input.read(buffer)) != -1) {
            total += count;
            if (total > limit) throw new IOException("Допустимый размер файла превышен");
            output.write(buffer, 0, count);
        }
        return total;
    }
}
