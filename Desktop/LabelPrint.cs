using System.Drawing.Drawing2D;
using System.Drawing.Printing;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;
using ZXing.QrCode.Internal;

namespace BoxInventory.Windows;

internal static class LabelPrint
{
    internal static BitMatrix Code(string id) => new QRCodeWriter().encode("boxinv:v1:" + id, BarcodeFormat.QR_CODE,
        0, 0, new Dictionary<EncodeHintType, object>
        {
            [EncodeHintType.MARGIN] = 4,
            [EncodeHintType.ERROR_CORRECTION] = ErrorCorrectionLevel.M
        });

    internal static void Draw(Graphics graphics, float width, float height, Box box, BitMatrix qr)
    {
        float margin = 1.2f;
        float side = Math.Min(height - margin * 2, width * .54f);
        float leftWidth = width - side - margin * 2;
        bool stacked = leftWidth < 19f && height > width * .85f;
        if (stacked) side = Math.Min(width - margin * 2, height - 12);
        float qrX = stacked ? (width - side) / 2 : width - side - margin;
        float qrY = stacked ? 1f : (height - side) / 2;
        graphics.SmoothingMode = SmoothingMode.None;
        graphics.FillRectangle(Brushes.White, 0, 0, width, height);
        float module = side / qr.Width;
        for (int y = 0; y < qr.Height; y++)
        {
            int x = 0;
            while (x < qr.Width)
            {
                if (!qr[x, y]) { x++; continue; }
                int start = x;
                while (x < qr.Width && qr[x, y]) x++;
                graphics.FillRectangle(Brushes.Black, qrX + start * module, qrY + y * module, (x - start) * module, module);
            }
        }
        float textWidth = stacked ? width - 2 * margin : Math.Max(1f, leftWidth);
        float yText = stacked ? qrY + side : Math.Max(margin, height * .19f);
        using var title = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        using var small = new Font("Segoe UI", 7.5f);
        using var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.LineLimit };
        graphics.DrawString(box.Name, title, Brushes.Black,
            new RectangleF(margin, yText, textWidth, Math.Max(4f, Math.Min(13f, height - yText - 4f))), format);
        string code = box.Id[..8].ToUpperInvariant();
        graphics.DrawString(code, small, Brushes.Black, new RectangleF(margin, height - 4.5f, textWidth, 4f), format);
    }

    internal static Bitmap Preview(Box box, int width, int height)
    {
        const float pixelsPerMillimeter = 8;
        var bitmap = new Bitmap((int)(width * pixelsPerMillimeter), (int)(height * pixelsPerMillimeter));
        bitmap.SetResolution(pixelsPerMillimeter * 25.4f, pixelsPerMillimeter * 25.4f);
        using Graphics graphics = Graphics.FromImage(bitmap);
        graphics.PageUnit = GraphicsUnit.Millimeter;
        Draw(graphics, width, height, box, Code(box.Id));
        return bitmap;
    }

    internal static void Print(IWin32Window owner, Box box, int width, int height)
    {
        using var document = new PrintDocument
        {
            DocumentName = $"Box {box.Name} ({box.Id[..8]})",
            OriginAtMargins = false
        };
        using var choose = new PrintDialog { Document = document, UseEXDialog = true, AllowSelection = false };
        if (choose.ShowDialog(owner) != DialogResult.OK) return;
        int widthHundredths = Units(width);
        int heightHundredths = Units(height);
        var available = document.PrinterSettings.PaperSizes.Cast<PaperSize>().FirstOrDefault(size =>
            Math.Abs(size.Width - widthHundredths) <= 2 && Math.Abs(size.Height - heightHundredths) <= 2);
        document.DefaultPageSettings.PaperSize = available ?? new PaperSize($"{width} × {height} mm", widthHundredths, heightHundredths);
        document.DefaultPageSettings.Margins = new Margins(0, 0, 0, 0);
        document.DefaultPageSettings.Landscape = false;
        BitMatrix qr = Code(box.Id);
        document.PrintPage += (_, page) =>
        {
            var graphics = page.Graphics ?? throw new InvalidOperationException("Драйвер не предоставил страницу.");
            const float mm = .254f;
            var printable = page.PageSettings.PrintableArea;
            float printableWidth = Math.Min(width, printable.Width * mm);
            float printableHeight = Math.Min(height, printable.Height * mm);
            if (printableWidth < 17 || printableHeight < 16)
                throw new InvalidOperationException("Выберите формат этикетки в настройках драйвера.");
            graphics.PageUnit = GraphicsUnit.Millimeter;
            Draw(graphics, printableWidth, printableHeight, box, qr);
            page.HasMorePages = false;
        };
        document.Print();
    }

    private static int Units(int millimeters) => (int)Math.Round(millimeters * 100 / 25.4);
}
