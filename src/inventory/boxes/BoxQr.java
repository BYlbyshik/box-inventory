package inventory.boxes;

import android.graphics.Bitmap;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.Paint;
import android.graphics.Typeface;
import android.graphics.pdf.PdfDocument;
import android.os.Bundle;
import android.os.CancellationSignal;
import android.os.ParcelFileDescriptor;
import android.print.PageRange;
import android.print.PrintAttributes;
import android.print.PrintDocumentAdapter;
import android.print.PrintDocumentInfo;
import android.print.pdf.PrintedPdfDocument;
import android.content.Context;
import android.text.TextPaint;
import android.text.TextUtils;

import com.google.zxing.BarcodeFormat;
import com.google.zxing.EncodeHintType;
import com.google.zxing.WriterException;
import com.google.zxing.common.BitMatrix;
import com.google.zxing.qrcode.QRCodeWriter;
import com.google.zxing.qrcode.decoder.ErrorCorrectionLevel;

import java.io.FileOutputStream;
import java.io.IOException;
import java.io.OutputStream;
import java.util.EnumMap;

final class BoxQr {
    private static final String PREFIX = "boxinv:v1:";

    static String code(String id) { return PREFIX + id; }

    static String idFromCode(String code) {
        if (code == null || !code.startsWith(PREFIX)) return null;
        String id = code.substring(PREFIX.length());
        return Inventory.isId(id) ? id : null;
    }

    static BitMatrix matrix(String id) {
        EnumMap<EncodeHintType, Object> hints = new EnumMap<>(EncodeHintType.class);
        hints.put(EncodeHintType.MARGIN, 4);
        hints.put(EncodeHintType.ERROR_CORRECTION, ErrorCorrectionLevel.M);
        try {
            return new QRCodeWriter().encode(code(id), BarcodeFormat.QR_CODE, 0, 0, hints);
        } catch (WriterException error) {
            throw new IllegalStateException(error);
        }
    }

    static Bitmap bitmap(String id) {
        BitMatrix qr = matrix(id);
        int side = qr.getWidth() * 12;
        Bitmap bitmap = Bitmap.createBitmap(side, side, Bitmap.Config.ARGB_8888);
        new Canvas(bitmap).drawColor(Color.WHITE);
        drawCode(new Canvas(bitmap), qr, 0, 0, side);
        return bitmap;
    }

    private static void drawCode(Canvas canvas, BitMatrix qr, float x, float y, float side) {
        Paint ink = new Paint();
        ink.setColor(Color.BLACK);
        float module = side / qr.getWidth();
        for (int row = 0; row < qr.getHeight(); row++) {
            for (int column = 0; column < qr.getWidth(); column++) {
                if (qr.get(column, row)) canvas.drawRect(x + column * module, y + row * module,
                        x + (column + 1) * module, y + (row + 1) * module, ink);
            }
        }
    }

    static void writePdf(Inventory.Box box, OutputStream output) throws IOException {
        PdfDocument document = new PdfDocument();
        try {
            PdfDocument.Page page = document.startPage(new PdfDocument.PageInfo.Builder(595, 842, 1).create());
            drawLabel(page.getCanvas(), 34, 34, 1f, box);
            document.finishPage(page);
            document.writeTo(output);
        } finally {
            document.close();
        }
    }

    private static void drawLabel(Canvas canvas, int x, int y, float scale, Inventory.Box box) {
        canvas.save();
        canvas.translate(x, y);
        canvas.scale(scale, scale);
        TextPaint text = new TextPaint(Paint.ANTI_ALIAS_FLAG);
        text.setColor(Color.BLACK);
        text.setStyle(Paint.Style.STROKE);
        canvas.drawRoundRect(0, 0, 227, 151, 6, 6, text);
        text.setStyle(Paint.Style.FILL);
        text.setTextSize(15);
        text.setTypeface(Typeface.DEFAULT_BOLD);
        String title = TextUtils.ellipsize(box.name, text, 203, TextUtils.TruncateAt.END).toString();
        canvas.drawText(title, 12, 21, text);
        drawCode(canvas, matrix(box.id), 8, 29, 113);
        text.setTypeface(Typeface.MONOSPACE);
        text.setTextSize(11);
        canvas.drawText(box.id.substring(0, 8).toUpperCase(java.util.Locale.ROOT), 128, 87, text);
        canvas.restore();
    }

    static PrintDocumentAdapter printer(Context context, Inventory.Box box) {
        return new PrintDocumentAdapter() {
            private PrintAttributes attributes;

            @Override public void onLayout(PrintAttributes old, PrintAttributes current,
                    CancellationSignal cancel, LayoutResultCallback result, Bundle extras) {
                if (cancel.isCanceled()) { result.onLayoutCancelled(); return; }
                attributes = current;
                result.onLayoutFinished(new PrintDocumentInfo.Builder("Box-" + box.id.substring(0, 8) + ".pdf")
                        .setContentType(PrintDocumentInfo.CONTENT_TYPE_DOCUMENT).setPageCount(1).build(),
                        !current.equals(old));
            }

            @Override public void onWrite(PageRange[] pages, ParcelFileDescriptor destination,
                    CancellationSignal cancel, WriteResultCallback result) {
                if (cancel.isCanceled()) { result.onWriteCancelled(); return; }
                PrintedPdfDocument document = new PrintedPdfDocument(context, attributes);
                try (OutputStream output = new ParcelFileDescriptor.AutoCloseOutputStream(destination)) {
                    PdfDocument.Page page = document.startPage(0);
                    android.graphics.Rect area = page.getInfo().getContentRect();
                    float scale = Math.min(1f, Math.min(area.width() / 227f, area.height() / 151f));
                    drawLabel(page.getCanvas(), 1, 1, Math.max(.01f, scale - .01f), box);
                    document.finishPage(page);
                    if (cancel.isCanceled()) { result.onWriteCancelled(); return; }
                    document.writeTo(output);
                } catch (IOException | RuntimeException error) {
                    result.onWriteFailed("Не удалось напечатать этикетку");
                    return;
                } finally {
                    document.close();
                }
                result.onWriteFinished(new PageRange[]{new PageRange(0, 0)});
            }
        };
    }
}
