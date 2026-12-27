namespace BoxInventory.Windows;

internal abstract class ThemedDialog : Form
{
    private Palette _palette;
    private bool _initialLayout = true;

    protected ThemedDialog(string title, Size size, Palette palette)
    {
        SuspendLayout();
        _palette = palette;
        Icon = DesktopTheme.AppIcon;
        Text = title;
        ClientSize = size;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        ShowInTaskbar = false;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = AppFonts.Body;
    }

    protected void ApplyPalette(Palette palette)
    {
        if (_initialLayout)
        {
            _initialLayout = false;
            ResumeLayout(performLayout: true);
        }
        _palette = palette;
        DesktopTheme.Apply(this, palette);
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        DesktopTheme.ApplyTitleBar(this, _palette);
    }
}

internal sealed class AppearanceDialog : ThemedDialog
{
    private readonly Dictionary<ThemeMode, DeskButton> _options = new();
    internal ThemeMode SelectedMode { get; private set; }

    internal AppearanceDialog(ThemeMode mode) : base("Настройки", new Size(495, 432), Palette.Resolve(mode))
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(17) };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 176));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 57));
        Controls.Add(root);
        root.Controls.Add(CatalogWindow.Caption("Внешний вид", AppFonts.Brand), 0, 0);
        var surface = new SurfacePanel { Padding = new Padding(13, 9, 13, 10), Margin = Padding.Empty };
        var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        content.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        content.Controls.Add(CatalogWindow.Caption("Тема", AppFonts.Strong), 0, 0);
        var modes = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        for (int i = 0; i < 3; i++) modes.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
        foreach (var (option, title) in new[] { (ThemeMode.System, "Системная"), (ThemeMode.Light, "Светлая"), (ThemeMode.Dark, "Тёмная") })
        {
            var button = new DeskButton(title, compact: true) { Dock = DockStyle.Fill, Margin = new Padding(0, 4, 7, 5) };
            button.Click += (_, _) => SelectMode(option);
            modes.Controls.Add(button, _options.Count, 0);
            _options.Add(option, button);
        }
        content.Controls.Add(modes, 0, 1);
        content.Controls.Add(CatalogWindow.Caption("Системная тема следует настройкам Windows.", AppFonts.Small, Tone.Muted), 0, 2);
        surface.Controls.Add(content);
        root.Controls.Add(surface, 0, 1);

        var guide = new SurfacePanel { Padding = new Padding(13, 9, 13, 11), Margin = new Padding(0, 10, 0, 0) };
        var shortcuts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 6 };
        shortcuts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        shortcuts.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var heading = CatalogWindow.Caption("Сочетания клавиш", AppFonts.Strong);
        shortcuts.Controls.Add(heading, 0, 0);
        shortcuts.SetColumnSpan(heading, 2);
        int row = 1;
        foreach (var (action, keys) in new[]
        {
            ("Поиск и сброс", "Ctrl+F  /  Esc"),
            ("Обновление и печать", "F5  /  Ctrl+P"),
            ("Открыть фото предмета", "Пробел"),
            ("Новая коробка или предмет в Mesh", "Ctrl+N  /  Ctrl+Shift+N"),
            ("Изменить выбранное в Mesh", "F2")
        })
        {
            shortcuts.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            shortcuts.Controls.Add(CatalogWindow.Caption(action, AppFonts.Small, Tone.Muted), 0, row);
            var hint = CatalogWindow.Caption(keys, AppFonts.Small, Tone.Accent);
            hint.AutoSize = true;
            hint.Anchor = AnchorStyles.Right;
            shortcuts.Controls.Add(hint, 1, row++);
        }
        guide.Controls.Add(shortcuts);
        root.Controls.Add(guide, 0, 2);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
        var save = new DeskButton("Сохранить", primary: true) { DialogResult = DialogResult.OK };
        var cancel = new DeskButton("Отмена") { DialogResult = DialogResult.Cancel };
        actions.Controls.Add(save);
        actions.Controls.Add(cancel);
        root.Controls.Add(actions, 0, 3);
        AcceptButton = save;
        CancelButton = cancel;
        SelectMode(mode);
    }

    private void SelectMode(ThemeMode mode)
    {
        SelectedMode = mode;
        foreach (var (option, button) in _options)
        {
            button.Chosen = option == mode;
            button.AccessibleDescription = button.Chosen ? "Выбранная тема" : "Выбрать тему";
        }
        ApplyPalette(Palette.Resolve(mode));
    }
}

internal sealed class LabelDialog : ThemedDialog
{
    private readonly NumericUpDown _width = new() { Minimum = 25, Maximum = 150, Width = 70 };
    private readonly NumericUpDown _height = new() { Minimum = 20, Maximum = 200, Width = 70 };
    private readonly PictureBox _preview = new() { SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Fill };
    private readonly Dictionary<(int Width, int Height), DeskButton> _presets = new();
    internal int LabelWidth => (int)_width.Value;
    internal int LabelHeight => (int)_height.Value;

    internal LabelDialog(Box box, int width, int height, Palette palette)
        : base("Печать этикетки", new Size(484, 462), palette)
    {
        var stack = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(16) };
        stack.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        stack.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        stack.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        stack.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        stack.RowStyles.Add(new RowStyle(SizeType.Absolute, 57));
        Controls.Add(stack);
        stack.Controls.Add(CatalogWindow.Caption("Размер этикетки", AppFonts.Brand), 0, 0);
        var presets = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1 };
        foreach (var size in new[] { (40, 30), (58, 40), (58, 60), (100, 150) })
        {
            presets.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25));
            var button = new DeskButton($"{size.Item1} × {size.Item2}", compact: true)
            {
                Dock = DockStyle.Fill, Margin = new Padding(0, 3, 5, 4)
            };
            button.Click += (_, _) => { _width.Value = size.Item1; _height.Value = size.Item2; };
            presets.Controls.Add(button, _presets.Count, 0);
            _presets.Add(size, button);
        }
        stack.Controls.Add(presets, 0, 1);
        var sizes = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false };
        _width.AccessibleName = "Ширина этикетки, мм";
        _height.AccessibleName = "Высота этикетки, мм";
        sizes.Controls.Add(new Label { Text = "Ширина, мм", AutoSize = true, Margin = new Padding(0, 6, 8, 0) });
        sizes.Controls.Add(_width);
        sizes.Controls.Add(new Label { Text = "Высота, мм", AutoSize = true, Margin = new Padding(12, 6, 8, 0) });
        sizes.Controls.Add(_height);
        stack.Controls.Add(sizes, 0, 2);
        var paper = new SurfacePanel { Padding = new Padding(14), Margin = Padding.Empty };
        paper.Controls.Add(_preview);
        stack.Controls.Add(paper, 0, 3);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
        Button print = new DeskButton("Выбрать принтер…", Glyph.Printer, primary: true);
        print.DialogResult = DialogResult.OK;
        Button cancel = new DeskButton("Отмена");
        cancel.DialogResult = DialogResult.Cancel;
        actions.Controls.Add(print);
        actions.Controls.Add(cancel);
        stack.Controls.Add(actions, 0, 4);
        AcceptButton = print;
        CancelButton = cancel;
        _width.Value = width;
        _height.Value = height;
        _width.ValueChanged += (_, _) => Render(box);
        _height.ValueChanged += (_, _) => Render(box);
        Render(box);
        ApplyPalette(palette);
    }

    private void Render(Box box)
    {
        foreach (var (size, button) in _presets)
            button.Chosen = size == (LabelWidth, LabelHeight);
        Image? old = _preview.Image;
        _preview.Image = LabelPrint.Preview(box, LabelWidth, LabelHeight);
        old?.Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _preview.Image?.Dispose();
        base.Dispose(disposing);
    }
}

internal sealed class PortalDialog : ThemedDialog
{
    private readonly TextBox _portal = new() { PlaceholderText = "https://имя.onlyoffice.com" };
    private readonly TextBox _folder = new() { PlaceholderText = "ID той же папки, что на телефоне" };
    private readonly TextBox _login = new() { PlaceholderText = "Почта аккаунта" };
    private readonly TextBox _secret = new() { UseSystemPasswordChar = true };
    private readonly TextBox _code = new() { PlaceholderText = "Если требуется" };
    private readonly CheckBox _byToken = new() { Text = "Использовать токен доступа OAuth", AutoSize = true };
    private readonly Label _secretTitle = new() { Text = "Пароль", AutoSize = true };

    internal PortalDialog(Palette palette) : base("Подключить DocSpace", new Size(515, 372), palette)
    {
        var stack = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(16) };
        stack.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        stack.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(stack);
        stack.Controls.Add(CatalogWindow.Caption("Подключение к DocSpace", AppFonts.Brand), 0, 0);
        var fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 7, Padding = new Padding(13, 8, 13, 3) };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 149));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 6; i++) fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 39));
        fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var card = new SurfacePanel();
        card.Controls.Add(fields);
        stack.Controls.Add(card, 0, 1);
        Add(fields, new Label { Text = "Адрес портала" }, _portal, 0);
        Add(fields, new Label { Text = "Папка" }, _folder, 1);
        fields.Controls.Add(_byToken, 1, 2);
        Add(fields, new Label { Text = "Имя пользователя" }, _login, 3);
        Add(fields, _secretTitle, _secret, 4);
        Add(fields, new Label { Text = "Код подтверждения" }, _code, 5);
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var connect = new DeskButton("Подключить", Glyph.Cloud, primary: true);
        var cancel = new DeskButton("Отмена");
        cancel.DialogResult = DialogResult.Cancel;
        connect.Click += (_, _) =>
        {
            try
            {
                PortalCloud.ParsePortal(_portal.Text.Trim());
                PortalCloud.Id(_folder.Text.Trim());
                if (_secret.Text.Length == 0 || (!_byToken.Checked && _login.Text.Trim().Length == 0))
                    throw new ArgumentException("Введите данные для входа.");
                DialogResult = DialogResult.OK;
            }
            catch (ArgumentException error)
            {
                MessageBox.Show(this, error.Message, "Подключение", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        };
        buttons.Controls.Add(connect);
        buttons.Controls.Add(cancel);
        fields.Controls.Add(buttons, 0, 6);
        fields.SetColumnSpan(buttons, 2);
        AcceptButton = connect;
        CancelButton = cancel;
        _byToken.CheckedChanged += (_, _) =>
        {
            _login.Enabled = _code.Enabled = !_byToken.Checked;
            _secretTitle.Text = _byToken.Checked ? "Токен" : "Пароль";
            _secret.Clear();
        };
        ApplyPalette(palette);
    }

    internal async Task<CloudLogin> GetLogin(CancellationToken stop)
    {
        string host = PortalCloud.ParsePortal(_portal.Text.Trim()).AbsoluteUri;
        string folder = PortalCloud.Id(_folder.Text.Trim());
        string secret = _secret.Text;
        _secret.Clear();
        string token = _byToken.Checked
            ? "Bearer " + secret.Trim()
            : await PortalCloud.SignIn(host, _login.Text.Trim(), secret, _code.Text.Trim(), stop);
        return new CloudLogin("docspace", $"{host} · папка {folder}",
            Catalog.CacheFor("docspace:" + host + ":" + folder), host, folder, token);
    }

    private static void Add(TableLayoutPanel layout, Label label, Control field, int row)
    {
        label.AutoSize = true;
        label.Anchor = AnchorStyles.Left;
        field.Dock = DockStyle.Fill;
        layout.Controls.Add(label, 0, row);
        layout.Controls.Add(field, 1, row);
    }
}
