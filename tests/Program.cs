using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using BoxInventory.Windows;
using ZXing;

await DocSpaceChecks.Run();
DesktopUiChecks.Run();

var root = Directory.CreateTempSubdirectory("inventory-checks-");
try
{
    await AppUpdateChecks.Run(root.FullName);
    var a = new Catalog(Path.Combine(root.FullName, "a"));
    var b = new Catalog(Path.Combine(root.FullName, "b"));
    var c = new Catalog(Path.Combine(root.FullName, "c"));
    string id = a.SaveBox(null, "Камеры", "Полка 1");
    using var image = new Bitmap(12, 12);
    using var jpeg = new MemoryStream();
    image.Save(jpeg, ImageFormat.Jpeg);
    byte[] photo = jpeg.ToArray();
    await DeletionChecks.Run(root.FullName, photo);
    a.SaveItem(id, null, "Плёнка", 4, false, photo);
    CopyRecords(a, b);

    // Independent edits made while the devices are offline.
    var original = a.Read().Single();
    a.SaveBox(original, "Фототехника", "Полка 2");
    a.SaveItem(id, original.Items.Single(), "Плёнка", 6, false, null);
    b.SaveItem(id, b.Read().Single().Items.Single(), "Плёнка", 3, false, null);
    CopyRecords(a, b);
    CopyRecords(b, a);
    CopyRecords(b, c);
    CopyRecords(b, c);

    foreach (var catalog in new[] { a, b, c })
    {
        var box = catalog.Read().Single();
        Check(box.Id == id && box.Name == "Фототехника" && box.Place == "Полка 2", "Stable ID after rename");
        Check(box.Items.Single().Quantity == 5, "Merge deltas exactly once");
        using var copy = catalog.ImageFor(box.Items.Single().Photo);
        Check(copy is { Width: 12, Height: 12 }, "Photo replicated");
    }
    Console.WriteLine("OK  Three replicas, offline edits, stable ID, photo and duplicate delivery");

    foreach (var (w, h) in new[] { (40, 30), (58, 40), (58, 60), (100, 150) })
    {
        using var label = LabelPrint.Preview(c.Read().Single(), w, h);
        var bounds = new Rectangle(0, 0, label.Width, label.Height);
        var pixels = label.LockBits(bounds, ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        byte[] buffer = new byte[pixels.Stride * pixels.Height];
        try { Marshal.Copy(pixels.Scan0, buffer, 0, buffer.Length); }
        finally { label.UnlockBits(pixels); }
        var result = new BarcodeReaderGeneric().Decode(buffer, label.Width, label.Height, RGBLuminanceSource.BitmapFormat.BGRA32);
        Check(result?.Text == "boxinv:v1:" + id, $"QR round-trip on {w} x {h} mm");
        Console.WriteLine($"OK  Label QR {w} x {h} mm");
    }

    string path = Path.Combine(root.FullName, "appearance.txt");
    foreach (var theme in Enum.GetValues<ThemeMode>())
    {
        ThemeSettings.Save(theme, path);
        Check(ThemeSettings.Load(path) == theme, "Saved theme");
    }
    Console.WriteLine("OK  Theme preferences");
}
finally
{
    root.Delete(recursive: true);
}

static void CopyRecords(Catalog from, Catalog to)
{
    foreach (string key in from.Ids().Reverse()) to.AcceptRecord(key, from.ReadRecord(key));
}

static void Check(bool success, string description)
{
    if (!success) throw new InvalidOperationException(description);
}
