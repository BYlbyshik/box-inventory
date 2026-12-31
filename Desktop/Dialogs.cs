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

    private readonly CheckBox _automatic = new() { Text = "Проверять раз в сутки", Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Label _versions = CatalogWindow.Caption("", AppFonts.Small, Tone.Accent);
    private readonly Label _updateNote = CatalogWindow.Caption("", AppFonts.Small, Tone.Muted);
    private readonly DeskButton _check = new("Проверить", Glyph.Refresh, compact: true);
    private readonly DeskButton _download = new("Обновить", compact: true, primary: true);
    private readonly DownloadTrack _progress = new() { Visible = false };
    private readonly DeskButton _save = new("Сохранить", primary: true);
    private readonly DeskButton _cancel = new("Отмена") { DialogResult = DialogResult.Cancel };
    private readonly DeskButton _copyIssue = new("Отчёт", Glyph.Copy, compact: true)
        { AccessibleName = "Скопировать отчёт о проверке обновлений", Visible = false };
    private readonly AppUpdates _updates;
    internal bool Restarting { get; private set; }
    internal ThemeMode SavedMode { get; private set; }
    private bool ChangedSettings => SelectedMode != SavedMode || _automatic.Checked != _updates.Automatic;

    internal AppearanceDialog(ThemeMode mode, AppUpdates updates, CancellationToken stop)
        : base("Настройки", new Size(550, 574), Palette.Resolve(mode))
    {
        _updates = updates;
        SavedMode = mode;
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(17) };
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 41));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 136));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 176));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 57));
        Controls.Add(root);
        root.Controls.Add(CatalogWindow.Caption("Настройки", AppFonts.Brand), 0, 0);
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
        root.Controls.Add(UpdateCard(stop), 0, 2);
        Shown += (_, _) => { _updates.Changed += UpdateState; UpdateState(); };
        FormClosed += (_, _) => _updates.Changed -= UpdateState;

        var guide = new SurfacePanel { Padding = new Padding(13, 9, 13, 11), Margin = new Padding(0, 10, 0, 0) };
        var shortcuts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 7 };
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
            ("Изменить выбранное в Mesh", "F2"),
            ("Удалить коробку из каталога", "Delete")
        })
        {
            shortcuts.RowStyles.Add(new RowStyle(SizeType.Absolute, 20));
            shortcuts.Controls.Add(CatalogWindow.Caption(action, AppFonts.Small, Tone.Muted), 0, row);
            var hint = CatalogWindow.Caption(keys, AppFonts.Small, Tone.Accent);
            hint.AutoSize = true;
            hint.Anchor = AnchorStyles.Right;
            shortcuts.Controls.Add(hint, 1, row++);
        }
        guide.Controls.Add(shortcuts);
        root.Controls.Add(guide, 0, 3);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Padding = new Padding(0, 10, 0, 0) };
        _save.Click += (_, _) => { if (SaveSettings()) DialogResult = DialogResult.OK; };
        actions.Controls.Add(_save);
        actions.Controls.Add(_cancel);
        root.Controls.Add(actions, 0, 4);
        AcceptButton = _save;
        CancelButton = _cancel;
        _automatic.CheckedChanged += (_, _) => UpdateState();
        FormClosing += (_, e) =>
        {
            if (!_updates.Updating || Restarting || e.CloseReason != CloseReason.UserClosing) return;
            e.Cancel = true;
            if (!_updates.Installing) _updates.CancelUpdate();
        };
        SelectMode(mode);
    }

    private Control UpdateCard(CancellationToken stop)
    {
        var card = new SurfacePanel { Padding = new Padding(13, 9, 13, 11), Margin = new Padding(0, 10, 0, 0) };
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.Controls.Add(CatalogWindow.Caption("Обновления с GitHub", AppFonts.Strong), 0, 0);
        _versions.TextAlign = ContentAlignment.MiddleRight;
        _versions.AutoSize = true;
        heading.Controls.Add(_versions, 1, 0);
        grid.Controls.Add(heading, 0, 0);
        grid.Controls.Add(_updateNote, 0, 1);
        _automatic.Checked = _updates.Automatic;
        _automatic.AccessibleDescription = "Проверять обновления при запуске не чаще одного раза в сутки.";
        var status = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        buttons.Controls.AddRange([_copyIssue, _check, _download]);
        status.Controls.AddRange([_automatic, _progress, buttons]);
        grid.Controls.Add(status, 0, 2);
        _copyIssue.Click += (_, _) =>
        {
            if (_updates.Report is not { } report) return;
            try
            {
                Clipboard.SetText(report);
                _copyIssue.Text = "Готово";
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                MessageBox.Show(this, "Буфер обмена занят. Повторите копирование.", "Обновления с GitHub");
            }
        };
        _check.Click += async (_, _) =>
        {
            if (_updates.Updating) _updates.CancelUpdate();
            else await _updates.CheckAsync(manual: true, stop);
        };
        _download.Click += async (_, _) => await InstallOrShowReleases(stop);
        card.Controls.Add(grid);
        return card;
    }

    private bool SaveSettings()
    {
        if (!ChangedSettings) return true;
        try
        {
            _updates.SetAutomatic(_automatic.Checked);
            if (SavedMode != SelectedMode) ThemeSettings.Save(SelectedMode);
            SavedMode = SelectedMode;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, "Не удалось сохранить настройки. Проверьте права на запись в профиле Windows.",
                "Настройки", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }
    }

    private async Task InstallOrShowReleases(CancellationToken stop)
    {
        if (_updates.Busy || stop.IsCancellationRequested) return;
        if (_updates.Available == null)
        {
            if (_updates.Error == null) return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppUpdates.ReleasesUrl)
                    { UseShellExecute = true })?.Dispose();
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException)
            {
                _updateNote.Text = "Не удалось открыть список версий. Проверьте браузер по умолчанию.";
            }
            return;
        }

        string? folder = null;
        if (_updates.ManualDownload)
        {
            using var select = new FolderBrowserDialog
            {
                UseDescriptionForTitle = true,
                Description = "Выберите папку для новой версии. «Коробки» сохранят настройки и перезапустятся."
            };
            if (select.ShowDialog(this) != DialogResult.OK) return;
            folder = select.SelectedPath;
        }
        if (!SaveSettings()) return;
        if (await _updates.UpdateAsync(stop, folder) && !IsDisposed)
        {
            Restarting = true;
            DialogResult = DialogResult.OK;
        }
    }

    private void UpdateState()
    {
        bool updating = _updates.Updating;
        bool problem = _updates.Error != null && !updating;
        bool available = _updates.Available != null;
        _versions.Text = available ? $"{AppUpdates.Installed}   →   {_updates.Available}" : $"Установлена {AppUpdates.Installed}";
        if (!updating || !_progress.Visible)
        {
            _progress.Visible = updating;
            _automatic.Visible = !updating;
            _save.Enabled = _cancel.Enabled = !updating;
            foreach (var option in _options.Values) option.Enabled = !updating;
            AcceptButton = updating ? null : _save;
            CancelButton = updating ? _check : _cancel;
            _check.DialogResult = DialogResult.None;
            _check.Icon = updating ? Glyph.Close : problem ? Glyph.None : Glyph.Refresh;
        }
        _check.Enabled = updating ? !_updates.Installing : !_updates.Busy;
        _check.Text = updating ? "Отменить" : "Проверить";
        _download.Enabled = !_updates.Busy;
        _download.Visible = !updating && (problem || available);
        _copyIssue.Text = "Отчёт";
        _copyIssue.Visible = problem;
        _automatic.Text = problem || (available && ChangedSettings) ? "Раз в сутки" : "Проверять раз в сутки";
        _download.Text = !available ? "Версии ↗"
            : _updates.ManualDownload ? "Выбрать папку…"
            : ChangedSettings ? "Сохранить и обновить" : "Обновить";
        if (updating)
        {
            _progress.SetProgress(_updates.Percent);
            _updateNote.Text = _updates.ProgressText;
            return;
        }
        _updateNote.Text = (_updates.Busy, _updates.Available, _updates.Error, _updates.LastCheck) switch
        {
            (true, _, _, _) => "Проверяем последнюю версию на GitHub…",
            (_, _, { } error, _) => error,
            (_, { }, _, _) => "«Коробки» скачают и проверят файл, установят обновление и перезапустятся.",
            (_, _, _, { } last) => $"Установлена последняя версия. Проверено {last.LocalDateTime:dd.MM.yyyy в HH:mm}.",
            _ => "Приложение само скачает и установит обновление после вашего подтверждения."
        };
    }

    private sealed class DownloadTrack : Control, IThemeControl
    {
        private Palette _palette = Palette.Light;
        private int _percent;

        internal DownloadTrack()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
            Dock = DockStyle.Fill;
            AccessibleRole = AccessibleRole.ProgressBar;
            TabStop = false;
        }

        public void UsePalette(Palette palette) { _palette = palette; Invalidate(); }

        internal void SetProgress(int percent)
        {
            _percent = Math.Clamp(percent, 0, 100);
            AccessibleName = $"Загружено {_percent} %";
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(_palette.Surface);
            float h = 7f * DeviceDpi / 96, y = (Height - h) / 2;
            Artwork.Round(e.Graphics, new RectangleF(0, y, Width, h), h / 2, _palette.Border);
            Artwork.Round(e.Graphics, new RectangleF(0, y, Width * (_percent / 100f), h), h / 2, _palette.Accent);
        }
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
        UpdateState();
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
    private readonly TextBox _portal = new() { PlaceholderText = "https://example.onlyoffice.com" };
    private readonly TextBox _key = new() { UseSystemPasswordChar = true };
    private readonly TextBox _folder = new() { Text = PortalCloud.DefaultFolder, PlaceholderText = PortalCloud.DefaultFolder };
    private readonly DeskButton _check = new("Проверить", Glyph.Refresh);
    private readonly DeskButton _connect = new("Подключить", Glyph.Cloud, primary: true);
    private readonly Dictionary<TextBox, Label> _captions = new();
    private readonly PortalFeedback _feedback;
    private readonly Action<CloudLogin> _save;
    private readonly string? _savedMark;
    private readonly Palette _palette;
    private CancellationTokenSource? _pending;

    internal PortalDialog(Palette palette, CloudLogin? current, Action<CloudLogin> save)
        : base("ONLYOFFICE DocSpace", new Size(574, 614), palette)
    {
        _palette = palette;
        _save = save;
        if (current is { Mode: "docspace" })
        {
            _portal.Text = current.Portal;
            _savedMark = PortalCloud.KeyMark(current.Token);
            _folder.Text = current.FolderPath ?? current.Folder ?? PortalCloud.DefaultFolder;
        }
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(20, 12, 20, 18)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 59));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 171));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
        var heading = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0, 0, 0, 10) };
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 54));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.Controls.Add(new GlyphView(Glyph.Cloud, tile: true) { Size = new Size(42, 42), Anchor = AnchorStyles.Left, Margin = Padding.Empty });
        heading.Controls.Add(CatalogWindow.Caption(Text, AppFonts.Brand));
        root.Controls.Add(heading, 0, 0);

        var fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 9 };
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        AddField(_portal, "Адрес портала", "Только HTTPS и имя портала, без пути к папке.");
        AddField(_key, "API-ключ", "Для просмотра достаточно чтения. Для удаления коробок нужна запись.");
        AddField(_folder, "Папка базы", "Путь в «Моих документах», например Склад/Коробки, или ID общей папки.");
        var card = new SurfacePanel { Padding = new Padding(17, 8, 17, 9), Margin = Padding.Empty };
        card.Controls.Add(fields);
        root.Controls.Add(card, 0, 1);
        _feedback = new PortalFeedback(palette) { Margin = new Padding(0, 12, 0, 0) };
        root.Controls.Add(_feedback, 0, 2);

        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, Margin = new Padding(0, 15, 0, 0) };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var cancel = new DeskButton("Отмена") { DialogResult = DialogResult.Cancel, Margin = Padding.Empty };
        actions.Controls.Add(cancel);
        actions.Controls.Add(_check);
        actions.Controls.Add(_connect);
        root.Controls.Add(actions, 0, 3);
        Controls.Add(root);
        CancelButton = cancel;
        _check.Click += async (_, _) => await Run(false);
        _connect.Click += async (_, _) => await Run(true);
        FormClosing += (_, _) => _pending?.Cancel();
        ApplyPalette(palette);
        ResetResult();
        ActiveControl = _portal.TextLength > 0 ? _key : _portal;

        void AddField(TextBox input, string name, string note)
        {
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            fields.RowStyles.Add(new RowStyle(SizeType.Absolute, 36));
            fields.RowStyles.Add(new RowStyle(SizeType.Percent, 33.33f));
            var label = CatalogWindow.Caption(name, AppFonts.Strong);
            _captions.Add(input, label);
            fields.Controls.Add(label);
            var border = new SurfacePanel(field: true) { Margin = Padding.Empty, Padding = new Padding(11, 8, 11, 0) };
            input.AccessibleName = name;
            input.AccessibleDescription = note;
            input.BorderStyle = BorderStyle.None;
            input.Dock = DockStyle.Top;
            input.Enter += (_, _) => border.Invalidate();
            input.Leave += (_, _) => border.Invalidate();
            input.TextChanged += (_, _) => { if (_pending == null) ResetResult(); };
            border.Click += (_, _) => input.Focus();
            border.Controls.Add(input);
            fields.Controls.Add(border);
            fields.Controls.Add(CatalogWindow.Caption(note, AppFonts.Small, Tone.Muted));
        }
    }

    private void ResetResult()
    {
        AcceptButton = _check;
        _check.Text = "Проверить";
        foreach (var label in _captions.Values) label.ForeColor = _palette.Text;
        _captions[_key].Text = _key.TextLength == 0 && _savedMark != null
            ? $"API-ключ   ·   Сохранённая метка {_savedMark}" : "API-ключ";
        _feedback.ShowState("Подключение к папке", "Проверка без изменений",
            "«Проверить» не меняет текущую базу. «Подключить» сохранит доступ и создаст недостающие папки, если у ключа есть право записи.", _palette.Accent);
    }

    private void ShowIssue(PortalIssue issue)
    {
        _feedback.ShowIssue(issue);
        AcceptButton = _check;
        _check.Text = "Проверить снова";
        TextBox? input = issue.Field switch
        {
            PortalField.Key => _key, PortalField.Portal => _portal, PortalField.Folder => _folder, _ => null
        };
        if (input == null) { _check.Focus(); return; }
        _captions[input].ForeColor = _feedback.Warning;
        input.Focus();
        input.SelectAll();
    }

    private async Task Run(bool connect)
    {
        if (_pending != null) return;
        using var request = new CancellationTokenSource();
        _pending = request;
        var step = PortalStep.Input;
        var trace = new PortalTrace();
        _captions[_key].Text = PortalCloud.KeyMark(_key.Text) is { } mark
            ? $"API-ключ   ·   Метка {mark}" : "API-ключ";
        void Report(PortalStep next)
        {
            step = next;
            if (request.IsCancellationRequested || IsDisposed) return;
            _feedback.ShowState(connect ? "Подключение" : "Проверка без изменений", PortalIssue.Label(next) + "…",
                "Ждём ответ DocSpace. Запрос можно отменить.", _palette.Accent);
        }
        foreach (var (input, label) in _captions) { input.ReadOnly = true; label.ForeColor = _palette.Text; }
        _check.Enabled = _connect.Enabled = false;
        PortalIssue? issue = null;
        try
        {
            if (connect)
            {
                var login = await PortalCloud.Connect(_portal.Text, _key.Text, _folder.Text, request.Token, progress: Report, trace: trace);
                if (request.IsCancellationRequested || IsDisposed) return;
                step = PortalStep.Save;
                _save(login);
                _key.Clear();
                DialogResult = DialogResult.OK;
                return;
            }
            var found = await PortalCloud.Check(_portal.Text, _key.Text, _folder.Text, request.Token, progress: Report, trace: trace);
            if (request.IsCancellationRequested || IsDisposed) return;
            _feedback.ShowState("Проверка завершена" + trace.Reply, found == null ? "Ключ принят, папка пока не найдена" : "Папка доступна для чтения",
                found == null ? "Проверьте путь. При подключении приложение попробует создать недостающие папки. Для этого нужны права на запись."
                              : $"DocSpace принял ключ. ID папки — {found.Folder}. Нажмите «Подключить», чтобы открыть каталог.",
                _palette.Success, trace.SuccessReport(found != null), "Запись не проверялась");
            _check.Text = "Проверить ещё раз";
            AcceptButton = _connect;
        }
        catch (Exception error) { issue = PortalIssue.From(error, step); }
        finally
        {
            _pending = null;
            if (!request.IsCancellationRequested && !IsDisposed)
            {
                foreach (var input in _captions.Keys) input.ReadOnly = false;
                _check.Enabled = _connect.Enabled = true;
                if (issue != null) ShowIssue(issue);
                else if (!connect) _connect.Focus();
            }
        }
    }
}

internal sealed class PortalFeedback : SurfacePanel
{
    private readonly Label _stage = CatalogWindow.Caption("", AppFonts.Small, Tone.Muted);
    private readonly Label _title = CatalogWindow.Caption("", AppFonts.Section);
    private readonly Label _hint = CatalogWindow.Caption("", AppFonts.Body);
    private readonly Label _success = CatalogWindow.Caption("", AppFonts.Small, Tone.Muted);
    private readonly DeskButton _copy = new("Скопировать отчёт", Glyph.Copy, compact: true)
        { Anchor = AnchorStyles.Right, Margin = Padding.Empty };
    private string? _report;
    internal Color Warning { get; }

    internal PortalFeedback(Palette palette)
    {
        Warning = SystemInformation.HighContrast ? palette.Text : palette.IsDark ? Color.FromArgb(255, 165, 151) : Color.FromArgb(175, 45, 37);
        Padding = new Padding(17, 10, 17, 9);
        var lines = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
        lines.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        lines.RowStyles.Add(new RowStyle(SizeType.Absolute, 19));
        lines.RowStyles.Add(new RowStyle(SizeType.Absolute, 29));
        lines.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        lines.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
        var actions = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Margin = Padding.Empty };
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        actions.Controls.Add(_success);
        actions.Controls.Add(_copy);
        _copy.Click += (_, _) =>
        {
            if (_report == null) return;
            try
            {
                Clipboard.SetText(_report);
                _copy.Text = "Отчёт скопирован";
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                _copy.Text = "Повторить копирование";
            }
        };
        lines.Controls.Add(_stage);
        lines.Controls.Add(_title);
        lines.Controls.Add(_hint);
        lines.Controls.Add(actions);
        Controls.Add(lines);
    }

    internal void ShowIssue(PortalIssue issue) => ShowState(issue.Stage, issue.Title, issue.Hint, Warning,
        issue.Report, issue.Progress);

    internal void ShowState(string stage, string title, string hint, Color ink, string? report = null, string progress = "")
    {
        _report = report;
        _copy.Visible = report != null;
        _copy.Text = "Скопировать отчёт";
        _success.Text = progress.Length != 0 ? progress
            : report != null ? "Отчёт без адресов и ключей" : "Сравните метку ключа и ID папки на устройствах.";
        _stage.Text = stage;
        _title.ForeColor = ink;
        _title.Text = title;
        _hint.Text = hint;
        AccessibleName = $"{stage}. {title}. {hint}";
    }
}

internal sealed class PortalDetailsDialog : ThemedDialog
{
    internal PortalDetailsDialog(Palette palette, PortalIssue issue, bool hasCache)
        : base("Синхронизация DocSpace", new Size(574, 305), palette)
    {
        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(20, 12, 20, 18) };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
        root.Controls.Add(CatalogWindow.Caption(hasCache ? "DocSpace · Показана сохранённая копия" : "DocSpace · Каталог не обновлён", AppFonts.Section));
        var feedback = new PortalFeedback(palette) { Margin = Padding.Empty };
        root.Controls.Add(feedback);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0, 15, 0, 0) };
        var retry = new DeskButton("Повторить", Glyph.Refresh, primary: true) { DialogResult = DialogResult.Retry };
        var cancel = new DeskButton("Закрыть") { DialogResult = DialogResult.Cancel };
        actions.Controls.Add(retry);
        actions.Controls.Add(new DeskButton("Настройки DocSpace", Glyph.Settings) { DialogResult = DialogResult.OK });
        actions.Controls.Add(cancel);
        root.Controls.Add(actions);
        Controls.Add(root);
        CancelButton = cancel;
        AcceptButton = retry;
        ApplyPalette(palette);
        feedback.ShowIssue(issue);
    }
}
