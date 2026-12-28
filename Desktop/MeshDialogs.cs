using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace BoxInventory.Windows;

internal abstract class EntryDialog : ThemedDialog
{
    protected readonly FlowLayoutPanel Fields;
    protected readonly DeskButton SaveButton;

    protected EntryDialog(string title, string button, int height, Palette palette)
        : base(title, new Size(480, height), palette)
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(17) };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        root.Controls.Add(CatalogWindow.Caption(title, AppFonts.Brand), 0, 0);
        var card = new SurfacePanel { Padding = new Padding(14, 8, 14, 8), Margin = Padding.Empty };
        Fields = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Dock = DockStyle.Fill, AutoScroll = true
        };
        Fields.SizeChanged += (_, _) =>
        {
            foreach (Control control in Fields.Controls)
                control.Width = Math.Max(1, Fields.ClientSize.Width - control.Margin.Horizontal - 2);
        };
        card.Controls.Add(Fields);
        root.Controls.Add(card, 0, 1);
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
            Padding = new Padding(0, 12, 0, 0), Margin = Padding.Empty
        };
        SaveButton = new DeskButton(button, primary: true);
        var cancel = new DeskButton("Отмена") { DialogResult = DialogResult.Cancel };
        actions.Controls.Add(SaveButton);
        actions.Controls.Add(cancel);
        root.Controls.Add(actions, 0, 2);
        Controls.Add(root);
        AcceptButton = SaveButton;
        CancelButton = cancel;
    }

    protected void Row(Control control, int height, int margin = 4)
    {
        control.Size = new Size(405, height);
        control.Margin = new Padding(0, margin, 0, 2);
        Fields.Controls.Add(control);
    }

    protected void Field(string label, Control control)
    {
        var caption = CatalogWindow.Caption(label, AppFonts.Strong);
        caption.Dock = DockStyle.None;
        Row(caption, 22);
        control.AccessibleName = label;
        Row(control, 26, 0);
    }

    protected void Note(string message)
    {
        var label = CatalogWindow.Caption(message, AppFonts.Small, Tone.Muted);
        label.Dock = DockStyle.None;
        label.AutoEllipsis = false;
        label.TextAlign = ContentAlignment.MiddleLeft;
        Row(label, 38, 0);
    }

    protected void Accept(Func<bool> valid)
    {
        SaveButton.Click += (_, _) => { if (valid()) DialogResult = DialogResult.OK; };
    }

    protected void Invalid(string text, Control? field = null)
    {
        MessageBox.Show(this, text, Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        field?.Focus();
    }
}

internal sealed class MeshPhraseDialog : EntryDialog
{
    private readonly TextBox _phrase = new() { UseSystemPasswordChar = true, MaxLength = 256 };
    internal string Phrase { get; private set; } = "";

    internal MeshPhraseDialog(Palette palette) : base("Локальная сеть (Mesh)", "Подключить", 322, palette)
    {
        Note("В одной локальной сети введите одинаковую фразу на всех устройствах. Регистр и пробелы важны.");
        Field("Фраза сети", _phrase);
        var show = new CheckBox { Text = "Показать фразу" };
        show.CheckedChanged += (_, _) => _phrase.UseSystemPasswordChar = !show.Checked;
        Row(show, 26);
        Note("Придумайте отдельную длинную фразу. Любой, кто её знает, может читать и менять общую базу в сети.");
        Accept(() =>
        {
            try { Phrase = MeshProtocol.Phrase(_phrase.Text); _phrase.Clear(); return true; }
            catch (ArgumentException error) { Invalid(error.Message, _phrase); return false; }
        });
        ApplyPalette(palette);
    }
}

internal sealed class MeshBoxDialog : EntryDialog
{
    private readonly TextBox _name = new() { MaxLength = 100 };
    private readonly TextBox _place = new() { MaxLength = 120 };
    internal string BoxName => _name.Text.Trim();
    internal string Place => _place.Text.Trim();

    internal MeshBoxDialog(Box? previous, Palette palette)
        : base(previous == null ? "Новая коробка" : "Изменить коробку", "Сохранить", 300, palette)
    {
        _name.Text = previous?.Name ?? "";
        _place.Text = previous?.Place ?? "";
        Field("Название", _name);
        Field("Место хранения (необязательно)", _place);
        Note("QR-код останется прежним при изменении названия и места хранения.");
        Accept(() =>
        {
            if (BoxName.Length > 0) return true;
            Invalid("Введите название коробки.", _name);
            return false;
        });
        ApplyPalette(palette);
    }
}

internal sealed class MeshItemDialog : EntryDialog
{
    private readonly TextBox _name = new() { MaxLength = 100 };
    private readonly NumericUpDown _quantity = new() { Maximum = 999999, ThousandsSeparator = true };
    private readonly Label _photo = CatalogWindow.Caption("", AppFonts.Small, Tone.Muted);
    internal string ItemName => _name.Text.Trim();
    internal int Quantity => (int)_quantity.Value;
    internal bool RemovePhoto { get; private set; }
    internal string? PhotoPath { get; private set; }

    internal MeshItemDialog(Item? previous, Palette palette)
        : base(previous == null ? "Новый предмет" : "Изменить предмет", "Сохранить", previous == null ? 340 : 380, palette)
    {
        _name.Text = previous?.Name ?? "";
        _quantity.Minimum = previous == null ? 1 : 0;
        _quantity.Value = previous?.Quantity ?? 1;
        Field("Название предмета", _name);
        Field("Количество, шт.", _quantity);
        if (previous != null)
        {
            Note("Чтобы убрать предмет из коробки, укажите количество 0.");
            _quantity.ValueChanged += (_, _) => SaveButton.Text = Quantity == 0 ? "Убрать из коробки" : "Сохранить";
        }
        var photos = new FlowLayoutPanel { WrapContents = false };
        var browse = new DeskButton("Приложить фото", Glyph.Photo, compact: true) { Margin = Padding.Empty };
        var remove = new DeskButton("Убрать фото", compact: true);
        browse.Click += (_, _) =>
        {
            using var select = new OpenFileDialog
            {
                Filter = "Фотографии (*.jpg;*.jpeg;*.png;*.bmp)|*.jpg;*.jpeg;*.png;*.bmp",
                Title = "Выберите фотографию предмета"
            };
            if (select.ShowDialog(this) != DialogResult.OK) return;
            PhotoPath = select.FileName;
            RemovePhoto = false;
            _photo.Text = Path.GetFileName(PhotoPath);
            remove.Enabled = true;
        };
        remove.Enabled = previous?.Photo != null;
        remove.Click += (_, _) => { PhotoPath = null; RemovePhoto = true; _photo.Text = "Фото не прикреплено"; remove.Enabled = false; };
        photos.Controls.Add(browse);
        photos.Controls.Add(remove);
        Row(photos, 40);
        _photo.Text = previous?.Photo == null ? "Фото не прикреплено" : "Фото прикреплено";
        _photo.Dock = DockStyle.None;
        Row(_photo, 24, 0);
        Accept(() =>
        {
            if (ItemName.Length > 0) return true;
            Invalid("Введите название предмета.", _name);
            return false;
        });
        ApplyPalette(palette);
    }

    internal static byte[] EncodePhoto(string path)
    {
        using Image original = Image.FromFile(path);
        double scale = Math.Min(1, 1440.0 / Math.Max(original.Width, original.Height));
        using var reduced = new Bitmap(Math.Max(1, (int)Math.Round(original.Width * scale)),
            Math.Max(1, (int)Math.Round(original.Height * scale)), PixelFormat.Format24bppRgb);
        using (Graphics canvas = Graphics.FromImage(reduced))
        {
            canvas.Clear(Color.White);
            canvas.InterpolationMode = InterpolationMode.HighQualityBicubic;
            canvas.DrawImage(original, 0, 0, reduced.Width, reduced.Height);
        }
        using var jpeg = new MemoryStream();
        reduced.Save(jpeg, ImageFormat.Jpeg);
        return jpeg.ToArray();
    }
}
