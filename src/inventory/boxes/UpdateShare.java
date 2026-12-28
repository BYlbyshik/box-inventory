package inventory.boxes;

import android.content.ContentProvider;
import android.content.ContentValues;
import android.database.Cursor;
import android.database.MatrixCursor;
import android.net.Uri;
import android.os.ParcelFileDescriptor;
import android.provider.OpenableColumns;

import java.io.File;
import java.io.FileNotFoundException;

/** Non-exported. The installer receives a read grant for exactly one verified APK. */
public final class UpdateShare extends ContentProvider {
    static final String TYPE = "application/vnd.android.package-archive";

    static Uri uri(String name) {
        return new Uri.Builder().scheme("content").authority("inventory.boxes.updates").appendPath(name).build();
    }

    private static boolean valid(Uri uri) {
        String name = uri.getLastPathSegment();
        return ApkUpdate.validName(name) && uri(name).equals(uri);
    }

    @Override public boolean onCreate() { return true; }
    @Override public String getType(Uri uri) { return valid(uri) ? TYPE : null; }

    private File file(Uri uri) throws FileNotFoundException {
        if (!valid(uri)) throw new FileNotFoundException();
        File file = new File(ApkUpdate.directory(getContext()), uri.getLastPathSegment());
        if (!file.isFile()) throw new FileNotFoundException();
        return file;
    }

    @Override public ParcelFileDescriptor openFile(Uri uri, String mode) throws FileNotFoundException {
        if (!"r".equals(mode)) throw new FileNotFoundException();
        return ParcelFileDescriptor.open(file(uri), ParcelFileDescriptor.MODE_READ_ONLY);
    }

    @Override public Cursor query(Uri uri, String[] projection, String selection, String[] args, String order) {
        String[] columns = projection != null ? projection : new String[]{OpenableColumns.DISPLAY_NAME, OpenableColumns.SIZE};
        MatrixCursor results = new MatrixCursor(columns);
        try {
            File file = file(uri);
            MatrixCursor.RowBuilder row = results.newRow();
            for (String column : columns) {
                if (OpenableColumns.DISPLAY_NAME.equals(column)) row.add("BoxInventory.apk");
                else if (OpenableColumns.SIZE.equals(column)) row.add(file.length());
                else row.add(null);
            }
        } catch (FileNotFoundException ignored) { }
        return results;
    }

    @Override public int delete(Uri uri, String filter, String[] args) { throw new UnsupportedOperationException(); }
    @Override public Uri insert(Uri uri, ContentValues values) { throw new UnsupportedOperationException(); }
    @Override public int update(Uri uri, ContentValues values, String filter, String[] args) { throw new UnsupportedOperationException(); }
}
