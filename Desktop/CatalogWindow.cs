namespace BoxInventory.Windows;

internal sealed class CatalogWindow : Form
{
    private readonly CancellationTokenSource _stop = new();
    private CancellationTokenSource? _refresh;
    private readonly System.Windows.Forms.Timer _poll = new() { Interval = 20_000 };
    private readonly ToolTip _tip = new() { ShowAlways = true };
    private readonly TextBox _search = new() { BorderStyle = BorderStyle.None, AccessibleName = "Поиск по каталогу" };
    private readonly SearchField _searchField;
    private readonly InventoryList _boxList = new(boxes: true);
    private readonly InventoryList _items = new(boxes: false);
    private readonly Label _catalogCount = Caption("", AppFonts.Small, Tone.Muted);
    private readonly Label _total = Caption("", AppFonts.Small, Tone.Accent);
    private readonly GlyphView _pin = new(Glyph.Pin) { Anchor = AnchorStyles.Left, Size = new Size(17, 17), Margin = Padding.Empty };
    private readonly BoxCode _qr = new();
    private readonly ColumnStyle _qrColumn = new(SizeType.Absolute, 101);
    private readonly Label _noBoxes = Caption("Пока нет коробок", AppFonts.Body, Tone.Muted);
    private readonly Label _title = Caption("", AppFonts.Title);
    private readonly Label _place = Caption("", AppFonts.Body, Tone.Muted);
    private readonly Label _id = Caption("", AppFonts.Small, Tone.Muted);
    private readonly Label _itemsCount = Caption("", AppFonts.Small, Tone.Muted);
    private readonly Label _noItems = Caption("Коробка пока пуста", AppFonts.Body, Tone.Muted);
    private readonly Label _photoName = Caption("", AppFonts.Small, Tone.Muted);
    private readonly Label _photoEmpty = Caption("Фото не прикреплено", AppFonts.Small, Tone.Muted);
    private readonly Label _status = Caption("База не подключена", AppFonts.Small, Tone.Muted);
    private readonly DeskButton _details = new("Подробнее", compact: true) { Visible = false, Margin = new Padding(6, 0, 8, 0) };
    private PortalIssue? _portalIssue;
    private readonly Label _lastUpdated = Caption("", AppFonts.Small, Tone.Muted);
    private readonly Label _dot = Caption("●", AppFonts.Small, Tone.Muted);
    private readonly Label _emptyTitle = Caption("", AppFonts.Brand);
    private readonly Label _emptyNote = Caption("", AppFonts.Body, Tone.Muted);
    private readonly DeskButton _print = new("Печать этикетки", Glyph.Printer, primary: true);
    private readonly DeskButton _sync = new("Обновить", Glyph.Refresh);
    private readonly DeskButton _account = new("Подключить базу", Glyph.Cloud);
    private readonly DeskButton _settings = new("Настройки", Glyph.Settings);
    private readonly AppUpdates _updates = new();
    private readonly DeskButton _copy = new("", Glyph.Copy, compact: true) { AccessibleName = "Копировать ID коробки" };
    private readonly DeskButton _sort = new("", Glyph.Sort, compact: true) { AccessibleName = "Сортировка коробок" };
    private readonly DeskButton _zoom = new("", Glyph.Expand, compact: true) { AccessibleName = "Увеличить фото" };
    private readonly DeskButton _newBox = new("Новая коробка", Glyph.Add, primary: true) { AccessibleName = "Новая коробка" };
    private readonly DeskButton _editBox = new("", Glyph.Edit, compact: true) { AccessibleName = "Изменить коробку" };
    private readonly DeskButton _deleteBox = new("", Glyph.Trash, compact: true) { AccessibleName = "Удалить коробку" };
    private readonly DeskButton _addItem = new("Добавить", Glyph.Add, primary: true, compact: true) { AccessibleName = "Добавить предмет" };
    private readonly DeskButton _editItem = new("", Glyph.Edit, compact: true) { AccessibleName = "Изменить предмет" };
    private readonly DeskButton _emptyAction = new("", primary: true);
    private readonly PictureBox _photo = new() { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "Фото выбранного предмета" };
    private readonly Panel _photoEmptyPanel = new() { Dock = DockStyle.Fill };
    private readonly TableLayoutPanel _detail = Grid(1, 2);
    private readonly TableLayoutPanel _body = Grid(2, 1);
    private readonly TableLayoutPanel _welcome = Grid(3, 3);
    private readonly SurfacePanel _empty = new();
    private IReadOnlyList<Box> _boxes = [];
    private ThemeMode _mode = ThemeSettings.Load();
    private Palette _palette = Palette.Light;
    private CloudLogin? _login;
    private CloudStorage? _cloud;
    private MeshNode? _mesh;
    private Catalog? _catalog;
    private bool _busy, _online;
    private string? _displayedPhoto;
    private enum Order { Recent, Name, Place }
    private Order _order;
    private int _width = 58, _height = 40;

    internal CatalogWindow()
    {
        SuspendLayout();
        Text = "Коробки";
        Icon = DesktopTheme.AppIcon;
        ClientSize = new Size(1160, 720);
        MinimumSize = new Size(815, 525);
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = AppFonts.Body;
        _searchField = new SearchField(_search);
        var frame = Grid(1, 3);
        frame.Padding = new Padding(22, 10, 22, 0);
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 69));
        frame.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        frame.RowStyles.Add(new RowStyle(SizeType.Absolute, 35));
        Controls.Add(frame);
        frame.Controls.Add(Header(), 0, 0);

        _body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 29));
        _body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 71));
        _body.Controls.Add(Sidebar(), 0, 0);
        _body.Controls.Add(Workspace(), 1, 0);
        var content = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        content.Controls.Add(_body);
        Welcome();
        content.Controls.Add(_welcome);
        frame.Controls.Add(content, 0, 1);
        frame.Controls.Add(StatusBar(), 0, 2);

        _sync.Enabled = _print.Enabled = false;
        _tip.SetToolTip(_copy, "Копировать постоянный ID");
        _tip.SetToolTip(_newBox, "Новая коробка  ·  Ctrl+N");
        _tip.SetToolTip(_editBox, "Изменить коробку  ·  F2 в каталоге");
        _tip.SetToolTip(_deleteBox, "Удалить коробку  ·  Delete в каталоге");
        _tip.SetToolTip(_addItem, "Добавить предмет  ·  Ctrl+Shift+N");
        _tip.SetToolTip(_editItem, "Изменить предмет  ·  F2 в списке предметов");
        _tip.SetToolTip(_zoom, "Увеличить фото  ·  Пробел в списке предметов");
        _tip.SetToolTip(_qr, "Открыть макет этикетки");
        _tip.SetToolTip(_sort, "Сортировка коробок");
        _tip.SetToolTip(_photo, "Увеличить фото");
        _tip.SetToolTip(_print, "Печать этикетки  ·  Ctrl+P");
        _tip.SetToolTip(_sync, "Обновить  ·  F5");
        _tip.SetToolTip(_search, "Поиск  ·  Ctrl+F    Сброс  ·  Esc");
        _sort.Click += (_, _) => ChooseSort();
        _photo.Cursor = Cursors.Hand;
        _photo.Click += (_, _) => ZoomPhoto();
        _zoom.Click += (_, _) => ZoomPhoto();
        _qr.Click += (_, _) => PrintLabel();
        _search.TextChanged += (_, _) => ShowBoxes();
        _boxList.SelectedIndexChanged += (_, _) => { if (!_boxList.ReplacingRows) ShowBox(); };
        _items.SelectedIndexChanged += (_, _) => { if (!_items.ReplacingRows) ShowPhoto(); };
        _account.Click += (_, _) => ChooseAccount(_account);
        _settings.Click += (_, _) => ChangeSettings();
        _updates.Changed += ShowUpdateHint;
        ShowUpdateHint();
        Shown += async (_, _) => await _updates.CheckAsync(manual: false, _stop.Token);
        _sync.Click += async (_, _) =>
        {
            if (_mesh != null) SetStatus("Ищем устройства с той же фразой…");
            await RefreshAsync();
        };
        _emptyAction.Click += async (_, _) =>
        {
            if (_search.Text.Trim().Length > 0) { _search.Clear(); _searchField.FocusEditor(); }
            else if (_portalIssue != null) _details.PerformClick();
            else if (_login == null) ChooseAccount(_emptyAction);
            else if (_mesh != null) await EditBoxAsync(null);
            else await RefreshAsync();
        };
        _newBox.Click += async (_, _) => await EditBoxAsync(null);
        _editBox.Click += async (_, _) => await EditBoxAsync(SelectedBox);
        _deleteBox.Click += async (_, _) => await DeleteBoxAsync();
        _addItem.Click += async (_, _) => await EditItemAsync(null);
        _editItem.Click += async (_, _) => { if (SelectedItem is { } item) await EditItemAsync(item); };
        _items.MouseDoubleClick += async (_, e) =>
        {
            if (e.Button != MouseButtons.Left || _items.IndexFromPoint(e.Location) < 0) return;
            if (_mesh == null) ZoomPhoto();
            else if (SelectedItem is { } item) await EditItemAsync(item);
        };
        _print.Click += (_, _) => PrintLabel();
        _copy.Click += (_, _) =>
        {
            if ((_boxList.SelectedItem as BoxRow)?.Box is not { } box) return;
            try
            {
                Clipboard.SetText(box.Id);
                _tip.Show("ID скопирован", _copy, 0, _copy.Height + 4, 1400);
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                _tip.Show("Буфер обмена занят", _copy, 0, _copy.Height + 4, 1400);
            }
        };
        _poll.Tick += async (_, _) => await RefreshAsync(background: true);
        Shown += async (_, _) =>
        {
            DesktopTheme.ApplyTitleBar(this, _palette);
            try
            {
                if (CloudLogin.Load() is { } saved)
                {
                    SetConnection(saved);
                    await RefreshAsync();
                }
            }
            catch { if (!IsDisposed) SetStatus("Подключите базу повторно."); }
            if (!IsDisposed) _poll.Start();
        };
        Activated += (_, _) => ApplyTheme();
        ResumeLayout(performLayout: true);
        SizeChanged += (_, _) => FitLayout();
        FitLayout();
        FormClosed += (_, _) =>
        {
            _poll.Dispose();
            _stop.Cancel();
            _mesh?.Dispose();
            _tip.Dispose();
            _photo.Image?.Dispose();
        };
        ApplyTheme(force: true);
        ShowBoxes();
        ActiveControl = null;
    }

    private Control Header()
    {
        var header = Grid(5, 1);
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 50));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var icon = new GlyphView(Glyph.Box, tile: true, solid: true) { Size = new Size(43, 43), Anchor = AnchorStyles.Left };
        header.Controls.Add(icon, 0, 0);
        header.Controls.Add(Caption("Коробки", AppFonts.Brand), 1, 0);
        foreach (DeskButton button in new[] { _sync, _account, _settings }) button.Anchor = AnchorStyles.Right;
        header.Controls.Add(_sync, 2, 0);
        header.Controls.Add(_account, 3, 0);
        header.Controls.Add(_settings, 4, 0);
        return header;
    }

    private void FitLayout()
    {
        bool compact = ClientSize.Width < 1020 * DeviceDpi / 96f;
        _title.Font = compact ? AppFonts.Brand : AppFonts.Title;
        _addItem.Text = compact ? "" : "Добавить";
        _print.Text = compact ? "Печать" : "Печать этикетки";
        _print.AccessibleName = "Печать этикетки";
        _qr.Visible = !compact;
        _qrColumn.Width = compact ? 0 : (int)Math.Round(101 * DeviceDpi / 96f);
    }

    private void Welcome()
    {
        _welcome.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _welcome.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 570));
        _welcome.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _welcome.RowStyles.Add(new RowStyle(SizeType.Percent, 43));
        _welcome.RowStyles.Add(new RowStyle(SizeType.Absolute, 350));
        _welcome.RowStyles.Add(new RowStyle(SizeType.Percent, 57));
        var stack = Grid(1, 5);
        stack.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
        stack.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
        for (int i = 0; i < 3; i++) stack.RowStyles.Add(new RowStyle(SizeType.Absolute, 84));
        var title = Caption("Где хранятся ваши коробки?", AppFonts.Title);
        title.TextAlign = ContentAlignment.MiddleCenter;
        stack.Controls.Add(title, 0, 0);
        var note = Caption("Выберите способ подключения. Его можно сменить в любой момент.", AppFonts.Body, Tone.Muted);
        note.TextAlign = ContentAlignment.TopCenter;
        stack.Controls.Add(note, 0, 1);
        var mesh = new SourceOption(Glyph.Network, "Локальная сеть (Mesh)", "Создание и редактирование на ПК и телефонах в одной сети");
        var drive = new SourceOption(Glyph.Cloud, "Google Диск", "Общий аккаунт Google для просмотра, печати и удаления коробок");
        var portal = new SourceOption(Glyph.Folder, "ONLYOFFICE DocSpace", "Папка по API-ключу. Для удаления коробок нужно право записи");
        mesh.Click += (_, _) => ConnectMesh();
        drive.Click += async (_, _) => await ConnectDrive();
        portal.Click += async (_, _) => await ConnectPortal();
        stack.Controls.Add(mesh, 0, 2);
        stack.Controls.Add(drive, 0, 3);
        stack.Controls.Add(portal, 0, 4);
        _welcome.Controls.Add(stack, 1, 1);
    }

    private Control Sidebar()
    {
        var card = new SurfacePanel { Padding = new Padding(13, 9, 13, 12), Margin = new Padding(0, 0, 12, 0) };
        var grid = Grid(1, 4);
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 49));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        card.Controls.Add(grid);
        var heading = Grid(3, 1);
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _catalogCount.TextAlign = ContentAlignment.MiddleRight;
        heading.Controls.Add(Caption("Каталог", AppFonts.Section), 0, 0);
        heading.Controls.Add(_catalogCount, 1, 0);
        _catalogCount.AutoSize = true;
        _catalogCount.Anchor = AnchorStyles.Right;
        _sort.Anchor = AnchorStyles.Right;
        heading.Controls.Add(_sort, 2, 0);
        grid.Controls.Add(heading, 0, 0);

        _tip.SetToolTip(_searchField, "Ctrl+F  ·  Поиск по названию, предмету, месту, ID или QR-коду");
        grid.Controls.Add(_searchField, 0, 1);
        _noBoxes.TextAlign = ContentAlignment.TopCenter;
        _noBoxes.Padding = new Padding(4, 18, 4, 0);
        grid.Controls.Add(ListResults(_boxList, _noBoxes), 0, 2);
        _newBox.Dock = DockStyle.Fill;
        _newBox.Margin = new Padding(0, 10, 0, 0);
        grid.Controls.Add(_newBox, 0, 3);
        return card;
    }

    private Control Workspace()
    {
        var workspace = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        _detail.RowStyles.Add(new RowStyle(SizeType.Absolute, 129));
        _detail.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _detail.Controls.Add(BoxHeading(), 0, 0);
        var lower = Grid(2, 1);
        lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 61));
        lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 39));
        lower.Controls.Add(ItemsPanel(), 0, 0);
        lower.Controls.Add(PhotoPanel(), 1, 0);
        _detail.Controls.Add(lower, 0, 1);
        workspace.Controls.Add(_detail);
        workspace.Controls.Add(_empty);
        EmptyWorkspace();
        return workspace;
    }

    private Control BoxHeading()
    {
        var card = new SurfacePanel { Padding = new Padding(18, 11, 17, 10), Margin = new Padding(0, 0, 0, 12) };
        var top = Grid(3, 2);
        top.ColumnStyles.Add(_qrColumn);
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.RowStyles.Add(new RowStyle(SizeType.Absolute, 55));
        top.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        top.Controls.Add(_qr, 0, 0);
        top.SetRowSpan(_qr, 2);
        top.Controls.Add(_title, 1, 0);
        var tools = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Anchor = AnchorStyles.Right, WrapContents = false, Margin = Padding.Empty };
        _deleteBox.Margin = _editBox.Margin = new Padding(6, 3, 0, 0);
        tools.Controls.Add(_deleteBox);
        tools.Controls.Add(_editBox);
        tools.Controls.Add(_print);
        top.Controls.Add(tools, 2, 0);
        var meta = Grid(5, 1);
        meta.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        meta.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) meta.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _place.Margin = new Padding(3, 0, 8, 0);
        _total.AutoSize = true;
        _total.Anchor = AnchorStyles.Right;
        _total.Margin = new Padding(0, 0, 18, 0);
        _id.AutoSize = true;
        _id.Anchor = AnchorStyles.Right;
        _copy.Anchor = AnchorStyles.Right;
        meta.Controls.Add(_pin, 0, 0);
        meta.Controls.Add(_place, 1, 0);
        meta.Controls.Add(_total, 2, 0);
        meta.Controls.Add(_id, 3, 0);
        meta.Controls.Add(_copy, 4, 0);
        top.Controls.Add(meta, 1, 1);
        top.SetColumnSpan(meta, 2);
        card.Controls.Add(top);
        return card;
    }

    private Control ItemsPanel()
    {
        var card = new SurfacePanel { Padding = new Padding(13, 10, 13, 11), Margin = new Padding(0, 0, 11, 0) };
        var grid = Grid(1, 3);
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        var heading = Grid(3, 1);
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        heading.Controls.Add(Caption("Содержимое", AppFonts.Section), 0, 0);
        _editItem.Anchor = _addItem.Anchor = AnchorStyles.Right;
        heading.Controls.Add(_editItem, 1, 0);
        heading.Controls.Add(_addItem, 2, 0);
        grid.Controls.Add(heading, 0, 0);
        var columns = Grid(2, 1);
        columns.Padding = new Padding(11, 0, 23, 0);
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        columns.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 48));
        columns.Controls.Add(_itemsCount, 0, 0);
        var quantity = Caption("Шт.", AppFonts.Small, Tone.Muted);
        quantity.TextAlign = ContentAlignment.MiddleRight;
        columns.Controls.Add(quantity, 1, 0);
        grid.Controls.Add(columns, 0, 1);
        _noItems.TextAlign = ContentAlignment.MiddleCenter;
        grid.Controls.Add(ListResults(_items, _noItems), 0, 2);
        card.Controls.Add(grid);
        return card;
    }

    private Control PhotoPanel()
    {
        var card = new SurfacePanel { Padding = new Padding(12, 10, 12, 10), Margin = Padding.Empty };
        var grid = Grid(1, 3);
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        var heading = Grid(2, 1);
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _zoom.Anchor = AnchorStyles.Right;
        heading.Controls.Add(Caption("Фото", AppFonts.Section), 0, 0);
        heading.Controls.Add(_zoom, 1, 0);
        grid.Controls.Add(heading, 0, 0);
        var preview = new SurfacePanel(field: true) { Margin = new Padding(0, 8, 0, 0), Padding = new Padding(8) };
        preview.Controls.Add(_photo);
        var centered = CenteredStack(height: 101);
        centered.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
        centered.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
        var icon = new GlyphView(Glyph.Photo, tile: true) { Size = new Size(45, 45), Anchor = AnchorStyles.None };
        centered.Controls.Add(icon, 0, 0);
        _photoEmpty.AutoEllipsis = false;
        _photoEmpty.TextAlign = ContentAlignment.MiddleCenter;
        centered.Controls.Add(_photoEmpty, 0, 1);
        _photoEmptyPanel.Controls.Add(Center(centered));
        preview.Controls.Add(_photoEmptyPanel);
        grid.Controls.Add(preview, 0, 1);
        _photoName.TextAlign = ContentAlignment.MiddleCenter;
        grid.Controls.Add(_photoName, 0, 2);
        card.Controls.Add(grid);
        return card;
    }

    private void EmptyWorkspace()
    {
        _empty.Padding = new Padding(24);
        var centered = CenteredStack(height: 238);
        centered.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
        centered.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
        centered.RowStyles.Add(new RowStyle(SizeType.Absolute, 51));
        centered.RowStyles.Add(new RowStyle(SizeType.Absolute, 53));
        var icon = new GlyphView(Glyph.Box, tile: true) { Size = new Size(70, 70), Anchor = AnchorStyles.None };
        centered.Controls.Add(icon, 0, 0);
        _emptyTitle.TextAlign = ContentAlignment.MiddleCenter;
        centered.Controls.Add(_emptyTitle, 0, 1);
        _emptyNote.TextAlign = ContentAlignment.TopCenter;
        _emptyNote.AutoEllipsis = false;
        _emptyNote.Padding = new Padding(12, 2, 12, 0);
        centered.Controls.Add(_emptyNote, 0, 2);
        _emptyAction.Anchor = AnchorStyles.None;
        centered.Controls.Add(_emptyAction, 0, 3);
        _empty.Controls.Add(Center(centered));
    }

    private Control StatusBar()
    {
        var footer = Grid(4, 1);
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 18));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _lastUpdated.AutoSize = true;
        _lastUpdated.Anchor = AnchorStyles.Right;
        _dot.AccessibleRole = AccessibleRole.None;
        footer.Controls.Add(_dot, 0, 0);
        footer.Controls.Add(_status, 1, 0);
        footer.Controls.Add(_details, 2, 0);
        footer.Controls.Add(_lastUpdated, 3, 0);
        _details.Click += async (_, _) =>
        {
            if (_portalIssue == null || _busy) return;
            using var dialog = new PortalDetailsDialog(_palette, _portalIssue, _boxes.Count != 0);
            _poll.Stop();
            var answer = dialog.ShowDialog(this);
            if (IsDisposed) return;
            _poll.Start();
            if (answer == DialogResult.Retry) await RefreshAsync();
            else if (answer == DialogResult.OK) await ConnectPortal();
        };
        return footer;
    }

    private static TableLayoutPanel Grid(int columns, int rows)
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = columns, RowCount = rows, Margin = Padding.Empty };
        // The default AutoSize cell is at least as wide as the widest panel's initial bounds.
        if (columns == 1) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        return grid;
    }

    private static Control ListResults(InventoryList list, Label message)
    {
        var viewport = Grid(2, 1);
        viewport.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        viewport.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 12));
        list.Margin = Padding.Empty;
        viewport.Controls.Add(list, 0, 0);
        viewport.Controls.Add(new ScrollRail(list) { Dock = DockStyle.Fill, Margin = Padding.Empty }, 1, 0);
        var results = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
        results.Controls.Add(message);
        results.Controls.Add(viewport);
        return results;
    }

    private static TableLayoutPanel CenteredStack(int height)
    {
        var stack = Grid(1, 4);
        stack.Height = height;
        return stack;
    }

    private static Control Center(TableLayoutPanel content)
    {
        var center = Grid(1, 3);
        center.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        center.RowStyles.Add(new RowStyle(SizeType.Absolute, content.Height));
        center.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
        center.Controls.Add(content, 0, 1);
        return center;
    }

    internal static Label Caption(string text, Font font, Tone tone = Tone.Text) =>
        new() { Text = text, Font = font, Dock = DockStyle.Fill, AutoEllipsis = true, Margin = Padding.Empty,
            TextAlign = ContentAlignment.MiddleLeft, Tag = tone, UseMnemonic = false };

    private void ShowUpdateHint()
    {
        if (_updates.Updating) return;
        string hint = _updates.Available is { } version
            ? $"Доступна версия {version}. Откройте настройки, чтобы обновить приложение."
            : $"Настройки  ·  Версия {AppUpdates.Installed}";
        _settings.Chosen = _updates.Available != null;
        _settings.AccessibleDescription = hint;
        _tip.SetToolTip(_settings, hint);
    }

    private void ChangeSettings()
    {
        using var settings = new AppearanceDialog(_mode, _updates, _stop.Token);
        settings.ShowDialog(this);
        if (settings.Restarting)
        {
            Application.Exit();
            return;
        }
        _mode = settings.SavedMode;
        ApplyTheme();
    }

    private void ApplyTheme(bool force = false)
    {
        Palette current = Palette.Resolve(_mode);
        if (!force && current == _palette) return;
        _palette = current;
        DesktopTheme.Apply(this, _palette);
        _dot.ForeColor = _online ? _palette.Success : _palette.Muted;
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if (message.Msg is 0x001A or 0x031A && IsHandleCreated && !IsDisposed) ApplyTheme();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (!_body.Visible) return base.ProcessCmdKey(ref msg, keyData);
        switch (keyData)
        {
            case Keys.Control | Keys.F:
                _searchField.FocusEditor();
                _search.SelectAll();
                return true;
            case Keys.Escape when _search.TextLength > 0:
                _search.Clear();
                return true;
            case Keys.Down or Keys.Enter when _search.Focused && SelectedBox != null:
                _boxList.Focus();
                return true;
            case Keys.Enter or Keys.Right when _boxList.Focused && SelectedItem != null:
                _items.Focus();
                return true;
            case Keys.Left when _items.Focused:
                _boxList.Focus();
                return true;
            case Keys.F2 when _boxList.Focused && _mesh != null:
                _editBox.PerformClick();
                return true;
            case Keys.Delete when _boxList.Focused && SelectedBox != null:
                _deleteBox.PerformClick();
                return true;
            case Keys.F2 or Keys.Enter when _items.Focused && _mesh != null:
                _editItem.PerformClick();
                return true;
            case Keys.Space or Keys.Enter when _items.Focused:
                ZoomPhoto();
                return true;
            case Keys.Control | Keys.N when _mesh != null:
                _newBox.PerformClick();
                return true;
            case Keys.Control | Keys.Shift | Keys.N when _mesh != null:
                _addItem.PerformClick();
                return true;
            case Keys.Control | Keys.P:
                _print.PerformClick();
                return true;
            case Keys.F5:
                _sync.PerformClick();
                return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void ZoomPhoto()
    {
        if (_photo.Image == null || SelectedItem is not { } item) return;
        // A live sync may replace and dispose the image while the preview is open.
        using Image copy = (Image)_photo.Image.Clone();
        using var dialog = new Form
        {
            Text = item.Name, StartPosition = FormStartPosition.CenterParent,
            Size = new Size(Width * 4 / 5, Height * 4 / 5), ShowInTaskbar = false, KeyPreview = true
        };
        var image = new PictureBox { Image = copy, Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom,
            Cursor = Cursors.Hand, AccessibleName = item.Name };
        image.Click += (_, _) => dialog.Close();
        dialog.KeyDown += (_, e) => { if (e.KeyCode is Keys.Escape or Keys.Space) dialog.Close(); };
        dialog.Controls.Add(image);
        DesktopTheme.Apply(dialog, _palette);
        dialog.Shown += (_, _) => DesktopTheme.ApplyTitleBar(dialog, _palette);
        dialog.ShowDialog(this);
    }

    private void SetConnection(CloudLogin login, bool save = false)
    {
        var catalog = new Catalog(login.Cache);
        var boxes = catalog.Read();
        MeshNode? mesh = null;
        CloudStorage? cloud = null;
        if (login.Mode == "mesh")
            mesh = new MeshNode(login.Token!, catalog, successful => MeshFinished(mesh!, catalog, successful));
        else cloud = CloudStorage.From(login);
        if (save) login.Save();
        CancelRefresh();
        _portalIssue = null;
        _details.Visible = false;
        _mesh?.Dispose();
        _mesh = mesh;
        _cloud = cloud;
        _login = login;
        _catalog = catalog;
        _boxes = boxes;
        _account.Icon = _mesh == null ? Glyph.Cloud : Glyph.Network;
        _account.Text = login.Mode switch { "mesh" => "Локальная сеть", "google" => "Google Диск", _ => "DocSpace" };
        _tip.SetToolTip(_account, "Сменить или отключить базу");
        _sync.Enabled = true;
        _lastUpdated.Text = "";
        if (_mesh != null)
        {
            SetStatus("Ищем устройства с той же фразой");
            _mesh.Start();
        }
        if (_search.TextLength > 0) _search.Clear();
        else ShowBoxes();
    }

    private void ConnectMesh()
    {
        if (_busy) return;
        using var entry = new MeshPhraseDialog(_palette);
        if (entry.ShowDialog(this) != DialogResult.OK) return;
        string phrase = entry.Phrase;
        try
        {
            var login = new CloudLogin("mesh", "Локальная сеть",
                Catalog.CacheFor(MeshProtocol.Version + "/catalog\n" + phrase), Token: phrase);
            SetConnection(login);
            login.Save();
        }
        catch (Exception error) { SetStatus("Не удалось подключить локальную сеть. " + Explain(error)); }
    }

    private async Task ConnectDrive()
    {
        if (_busy) return;
        using var choose = new OpenFileDialog { Filter = "OAuth JSON (*.json)|*.json",
            Title = "Выберите JSON OAuth-клиента Google Desktop app" };
        if (choose.ShowDialog(this) == DialogResult.OK)
            await ConnectAsync(stop => DriveCloud.SignIn(choose.FileName, stop));
    }

    private async Task ConnectPortal()
    {
        if (_busy) return;
        Busy(true);
        try
        {
            using var entry = new PortalDialog(_palette, _login, login => SetConnection(login, save: true));
            if (entry.ShowDialog(this) != DialogResult.OK) return;
            SetStatus("DocSpace подключён. Загружаем каталог…");
        }
        catch (Exception error) { ShowPortalIssue(PortalIssue.From(error, PortalStep.Save)); return; }
        finally { if (!IsDisposed) Busy(false); }
        if (!IsDisposed) await RefreshAsync();
    }

    private void ChooseSort()
    {
        var menu = new ContextMenuStrip();
        foreach (var (order, title) in new[] { (Order.Recent, "Сначала новые"), (Order.Name, "По названию"), (Order.Place, "По месту хранения") })
        {
            var option = new ToolStripMenuItem(title) { Checked = order == _order };
            option.Click += (_, _) =>
            {
                _order = order;
                _sort.Chosen = order != Order.Recent;
                _tip.SetToolTip(_sort, title);
                ShowBoxes();
            };
            menu.Items.Add(option);
        }
        menu.ShowCheckMargin = true;
        ShowMenu(menu, _sort);
    }

    private void ChooseAccount(Control anchor)
    {
        if (_busy) return;
        var menu = new ContextMenuStrip();
        menu.Items.Add("Локальная сеть (Mesh)", null, (_, _) => ConnectMesh());
        menu.Items.Add("Google Диск", null, async (_, _) => await ConnectDrive());
        menu.Items.Add("ONLYOFFICE DocSpace", null, async (_, _) => await ConnectPortal());
        if (_login != null)
        {
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Отключить", null, (_, _) =>
            {
                CloudLogin.Clear();
                CancelRefresh();
                _mesh?.Dispose();
                _mesh = null;
                _login = null;
                _cloud = null;
                _catalog = null;
                _boxes = [];
                _sync.Enabled = false;
                _account.Text = "Подключить базу";
                SetStatus("Синхронизация отключена");
                _lastUpdated.Text = "";
                if (_search.TextLength > 0) _search.Clear();
                else ShowBoxes();
            });
        }
        ShowMenu(menu, anchor);
    }

    private void ShowMenu(ContextMenuStrip menu, Control anchor)
    {
        DesktopTheme.ApplyMenu(menu, _palette);
        menu.Closed += (_, _) =>
        {
            if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(menu.Dispose));
            else menu.Dispose();
        };
        menu.Show(anchor, new Point(0, anchor.Height + 5));
    }

    private async Task ConnectAsync(Func<CancellationToken, Task<CloudLogin>> connect)
    {
        if (_busy) return;
        bool connected = false;
        Busy(true, "Подключение к облаку…");
        try
        {
            CloudLogin login = await connect(_stop.Token);
            CloudStorage cloud = CloudStorage.From(login);
            await cloud.List(_stop.Token);
            login.Save();
            SetConnection(login);
            connected = true;
        }
        catch (Exception error) { if (!IsDisposed) SetStatus("Подключение. " + Explain(error)); }
        finally { if (!IsDisposed) Busy(false); }
        if (!IsDisposed && connected) await RefreshAsync();
    }

    private void CancelRefresh()
    {
        _refresh?.Cancel();
        _refresh = null;
    }

    private async Task RefreshAsync(bool background = false)
    {
        if (_mesh != null)
        {
            _mesh.Poke();
            return;
        }
        if (_busy || _catalog == null || _cloud == null || IsDisposed) return;
        // Polls must not toggle buttons, move keyboard focus or replace a meaningful status.
        if (!background && _portalIssue == null) SetStatus("Синхронизация…");
        if (_refresh != null) return;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
        _refresh = request;
        Catalog catalog = _catalog;
        CloudStorage cloud = _cloud;
        try
        {
            var boxes = await Task.Run(() => catalog.Pull(cloud, request.Token), request.Token);
            if (IsDisposed || request.IsCancellationRequested) return;
            bool updateView = !ReferenceEquals(_boxes, boxes) || (_portalIssue != null && _boxes.Count == 0);
            string provider = _login?.Mode == "google" ? "Google Диск" : "DocSpace";
            SetStatus($"{provider}   ·   {_login?.Account}", online: true);
            if (updateView) { _boxes = boxes; ShowBoxes(keepPosition: true); }
            _lastUpdated.Text = $"Обновлено в {DateTime.Now:HH:mm}";
        }
        catch (Exception error)
        {
            if (IsDisposed || request.IsCancellationRequested) return;
            if (cloud is PortalCloud) ShowPortalIssue(PortalIssue.From(error, PortalStep.Local));
            else SetStatus("Показана последняя копия. " + Explain(error));
        }
        finally { if (ReferenceEquals(_refresh, request)) _refresh = null; }
    }

    internal static string Explain(Exception error) => error switch
    {
        PortalIssue issue => $"{issue.Stage} · {issue.Message}",
        HttpRequestException { StatusCode: System.Net.HttpStatusCode.Unauthorized or System.Net.HttpStatusCode.Forbidden } =>
            "Проверьте права на облако и подключите аккаунт повторно.",
        HttpRequestException { StatusCode: { } status } => $"Облако ответило HTTP {(int)status}.",
        OperationCanceledException => "Время ожидания истекло.",
        InvalidDataException or ArgumentException or InvalidOperationException => error.Message,
        _ => "Не удалось связаться с хранилищем."
    };

    private void SetStatus(string message, bool online = false)
    {
        if (_portalIssue == null && _online == online && _status.Text == message) return;
        _portalIssue = null;
        _details.Visible = false;
        _online = online;
        _status.Text = message;
        _tip.SetToolTip(_status, message);
        _dot.ForeColor = online ? _palette.Success : _palette.Muted;
    }

    private void ShowPortalIssue(PortalIssue issue)
    {
        if (_portalIssue?.Stage == issue.Stage && _portalIssue.Message == issue.Message)
        {
            _portalIssue = issue; // Keep the latest confirmed step without redrawing the same error.
            return;
        }
        _online = false;
        _dot.ForeColor = _palette.Muted;
        _status.Text = $"DocSpace   ·   {issue.Title}" + (issue.Status is { } code ? $"   ·   HTTP {(int)code}" : "");
        _portalIssue = issue;
        _details.Visible = true;
        _tip.SetToolTip(_status, $"{issue.Stage}\n{issue.Message}");
        if (_boxes.Count == 0 && _search.TextLength == 0) ShowBoxes(keepPosition: true);
    }

    private void Busy(bool busy, string? message = null)
    {
        _busy = busy;
        _details.Enabled = !busy;
        _sync.Enabled = !busy && (_cloud != null || _mesh != null);
        _welcome.Enabled = _account.Enabled = !busy;
        _newBox.Enabled = _editBox.Enabled = _addItem.Enabled = !busy;
        _deleteBox.Enabled = !busy && SelectedBox != null;
        _editItem.Enabled = !busy && SelectedItem != null;
        _emptyAction.Enabled = !busy;
        if (message != null) SetStatus(message);
    }

    private void ShowBoxes(bool keepPosition = false)
    {
        bool welcome = _catalog == null && _boxes.Count == 0;
        _welcome.Visible = welcome;
        _body.Visible = _sync.Visible = _account.Visible = !welcome;
        string query = _search.Text.Trim();
        const string prefix = "boxinv:v1:";
        if (query.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && Guid.TryParse(query[prefix.Length..], out var code))
            query = code.ToString();
        _items.Query = query;
        string? selected = SelectedBox?.Id;
        IEnumerable<Box> ordered = _order switch
        {
            Order.Name => _boxes.OrderBy(box => box.Name, StringComparer.CurrentCultureIgnoreCase),
            Order.Place => _boxes.OrderBy(box => box.Place.Length == 0).ThenBy(box => box.Place,
                StringComparer.CurrentCultureIgnoreCase).ThenBy(box => box.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => _boxes
        };
        var rows = ordered.Where(box => query.Length == 0 ||
                (box.Name + " " + box.Place + " " + box.Id).Contains(query, StringComparison.CurrentCultureIgnoreCase)
                || box.Items.Any(item => item.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase)))
            .Select(box => new BoxRow(box)).ToArray();
        int index = Array.FindIndex(rows, row => row.Box.Id == selected);
        if (index < 0 && rows.Length > 0)
            index = keepPosition ? Math.Clamp(_boxList.SelectedIndex, 0, rows.Length - 1) : 0;
        _boxList.ReplaceRows(rows, index, keepPosition, row => row.Box.Id);
        _catalogCount.Text = query.Length == 0 ? _boxes.Count.ToString() : $"{_boxList.Items.Count} / {_boxes.Count}";
        _noBoxes.Text = query.Length != 0 ? "Ничего не найдено" :
            _portalIssue == null ? "Пока нет коробок" : "Список недоступен";
        bool hasBoxes = _boxList.Items.Count > 0;
        _boxList.Parent!.Visible = hasBoxes;
        _noBoxes.Visible = !hasBoxes;
        _newBox.Visible = _mesh != null;
        ShowBox(keepPosition && SelectedBox?.Id == selected);
    }

    private void ShowBox(bool keepPosition = false)
    {
        Box? box = SelectedBox;
        _detail.Visible = box != null;
        _empty.Visible = box == null;
        if (box == null)
        {
            bool filtered = _search.Text.Trim().Length != 0;
            _emptyTitle.Text = filtered ? "Коробка не найдена" : _login == null ? "Подключите общую базу" : "В каталоге пока нет коробок";
            _emptyNote.Text = filtered ? "Попробуйте название коробки, предмета, место хранения или ID."
                : _login == null ? "Подключитесь через локальную сеть, Google Диск или DocSpace."
                : _mesh != null ? "Создайте коробку или дождитесь появления других устройств."
                : "Создайте коробку в мобильном приложении. Она появится после синхронизации.";
            _emptyAction.Text = filtered ? "Сбросить поиск" : _login == null ? "Подключить базу"
                : _mesh != null ? "Создать коробку" : "Обновить";
            if (!filtered && _portalIssue is { } issue)
            {
                _emptyTitle.Text = "Каталог не загружен";
                _emptyNote.Text = $"{issue.Title}\n{issue.Stage}";
                _emptyAction.Text = "Как исправить";
            }
        }
        _title.Text = box?.Name ?? "";
        _place.Text = box?.Place is { Length: > 0 } place ? place : "Место не указано";
        _tip.SetToolTip(_place, _place.Text);
        _tip.SetToolTip(_title, _title.Text);
        _qr.Display(box?.Id);
        _total.Text = box == null ? "" : $"Всего {box.Items.Sum(item => (long)item.Quantity):N0} шт.";
        _id.Text = box == null ? "" : "ID  " + box.Id[..8].ToUpperInvariant();
        _tip.SetToolTip(_id, box?.Id ?? "");
        _print.Enabled = box != null;
        _deleteBox.Enabled = !_busy && box != null;
        _editBox.Visible = _addItem.Visible = _editItem.Visible = _mesh != null;
        string? selected = SelectedItem?.Id;
        var rows = box?.Items.Select(item => new ItemRow(item)).ToArray() ?? [];
        int index = Array.FindIndex(rows, row => row.Item.Id == selected);
        if (rows.Length > 0)
        {
            if (_items.Query.Length > 0 && (!keepPosition || index < 0))
            {
                bool Match(ItemRow row) => row.Item.Name.Contains(_items.Query, StringComparison.CurrentCultureIgnoreCase);
                int match = Array.FindIndex(rows, Match);
                if (match >= 0 && (index < 0 || !Match(rows[index]))) index = match;
            }
            if (index < 0) index = keepPosition ? Math.Clamp(_items.SelectedIndex, 0, rows.Length - 1) : 0;
        }
        _items.ReplaceRows(rows, index, keepPosition, row => row.Item.Id);
        int count = _items.Items.Count;
        _itemsCount.Text = $"Предметы   ·   {count} поз.";
        _items.Parent!.Visible = count > 0;
        _noItems.Visible = count == 0;
        _noItems.Text = _mesh == null ? "Коробка пока пуста" : "Добавьте первый предмет";
        ShowPhoto(keepPosition);
    }

    private void ShowPhoto(bool keepPosition = false)
    {
        Item? item = SelectedItem;
        _editItem.Enabled = !_busy && item != null;
        _photoName.Text = item?.Name ?? "";
        if (keepPosition && _photo.Image != null && _displayedPhoto == item?.Photo) return;
        Image? old = _photo.Image;
        Image? photo = null;
        if (item?.Photo != null)
        {
            try { photo = _catalog?.ImageFor(item.Photo); }
            catch (ArgumentException) { }
            catch (IOException) { }
        }
        _displayedPhoto = item?.Photo;
        _photo.Image = photo;
        old?.Dispose();
        _zoom.Visible = _photo.Visible = photo != null;
        _photoEmptyPanel.Visible = photo == null;
        _photoEmpty.Text = item == null ? "Выберите предмет" : photo == null && item.Photo != null ? "Фото недоступно" : "Фото не прикреплено";
    }

    private Box? SelectedBox => (_boxList.SelectedItem as BoxRow)?.Box;
    private Item? SelectedItem => (_items.SelectedItem as ItemRow)?.Item;

    private void MeshFinished(MeshNode mesh, Catalog catalog, bool successful)
    {
        if (IsDisposed || !IsHandleCreated) return;
        IReadOnlyList<Box>? latest = null;
        string? failure = null;
        try { latest = catalog.Read(); }
        catch (Exception error) { failure = "Не удалось обновить каталог. " + Explain(error); }
        try
        {
            BeginInvoke(new Action(() =>
            {
                if (!ReferenceEquals(_mesh, mesh)) return;
                if (failure != null) { SetStatus(failure); return; }
                if (latest != null && !ReferenceEquals(_boxes, latest))
                {
                    // Use the current projection if a local edit arrived after this exchange.
                    ReadCatalog(catalog);
                }
                if (successful)
                {
                    SetStatus("Локальная сеть · обмен завершён", online: true);
                    _lastUpdated.Text = $"Обновлено в {DateTime.Now:HH:mm}";
                }
            }));
        }
        catch (InvalidOperationException) { }
    }

    private void ReadCatalog(Catalog catalog)
    {
        var boxes = catalog.Read();
        if (ReferenceEquals(_boxes, boxes)) return;
        _boxes = boxes;
        ShowBoxes(keepPosition: true);
    }

    private async Task DeleteBoxAsync()
    {
        if (_busy || _catalog is not { } catalog || _login == null || SelectedBox is not { } box) return;
        CloudStorage? cloud = _cloud;
        if (_mesh == null && cloud == null) return;
        string source = _mesh != null ? "Локальная сеть (Mesh)" : $"{_account.Text}   ·   {_login.Account}";
        using var dialog = new DeleteBoxDialog(box, source, _palette);
        _poll.Stop();
        var answer = dialog.ShowDialog(this);
        if (IsDisposed) return;
        _poll.Start();
        if (answer != DialogResult.OK || !ReferenceEquals(_catalog, catalog)) return;
        // A live sync may have selected the next box while the confirmation was open.
        if (SelectedBox?.Id != box.Id)
        {
            SetStatus("Выбранная коробка уже недоступна. Каталог обновлён.");
            return;
        }

        CancelRefresh();
        Busy(true, "Удаляем коробку…");
        try
        {
            await Task.Run(() => catalog.DeleteBoxAsync(box, cloud, _stop.Token), _stop.Token);
            if (IsDisposed || !ReferenceEquals(_catalog, catalog)) return;
            ReadCatalog(catalog);
            _mesh?.Poke();
            SetStatus($"Коробка «{box.Name}» удалена.", online: cloud != null || _online);
        }
        catch (Exception error)
        {
            if (IsDisposed || !ReferenceEquals(_catalog, catalog)) return;
            if (error is InvalidOperationException) ReadCatalog(catalog);
            string reason = cloud is DriveCloud && error is HttpRequestException { StatusCode: System.Net.HttpStatusCode.Forbidden }
                ? "Google Диск отказал в доступе (HTTP 403). Проверьте право записи в данные приложения и подключите аккаунт заново."
                : Explain(error);
            if (error is PortalIssue issue) ShowPortalIssue(issue);
            else SetStatus("Не удалось удалить коробку. " + reason);
            MessageBox.Show(this, reason, "Не удалось удалить коробку", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        finally { if (!IsDisposed) Busy(false); }
    }

    private async Task EditBoxAsync(Box? previous)
    {
        if (_mesh == null || _catalog is not { } catalog || _busy) return;
        using var edit = new MeshBoxDialog(previous, _palette);
        if (edit.ShowDialog(this) != DialogResult.OK) return;
        string title = edit.BoxName, place = edit.Place;
        Busy(true);
        try
        {
            string id = await Task.Run(() => catalog.SaveBox(previous, title, place));
            if (!ReferenceEquals(_catalog, catalog) || IsDisposed) return;
            if (previous == null) _search.Clear();
            ReadCatalog(catalog);
            for (int i = 0; i < _boxList.Items.Count; i++)
                if ((_boxList.Items[i] as BoxRow)?.Box.Id == id) { _boxList.SelectedIndex = i; break; }
            _mesh?.Poke();
        }
        catch (Exception error) { if (!IsDisposed) SetStatus("Не удалось сохранить коробку. " + Explain(error)); }
        finally { if (!IsDisposed) Busy(false); }
    }

    private async Task EditItemAsync(Item? previous)
    {
        if (_mesh == null || _catalog is not { } catalog || SelectedBox is not { } box || _busy) return;
        using var edit = new MeshItemDialog(previous, _palette);
        if (edit.ShowDialog(this) != DialogResult.OK) return;
        string name = edit.ItemName;
        int quantity = edit.Quantity;
        bool removePhoto = edit.RemovePhoto;
        string? photoPath = edit.PhotoPath;
        Busy(true);
        try
        {
            await Task.Run(() => catalog.SaveItem(box.Id, previous, name, quantity, removePhoto,
                quantity > 0 && photoPath != null ? MeshItemDialog.EncodePhoto(photoPath) : null));
            if (!ReferenceEquals(_catalog, catalog) || IsDisposed) return;
            ReadCatalog(catalog);
            if (previous == null && SelectedBox?.Id == box.Id)
            {
                var existing = box.Items.Select(item => item.Id).ToHashSet();
                for (int i = 0; i < _items.Items.Count; i++)
                    if (_items.Items[i] is ItemRow row && row.Item.Name == name && !existing.Contains(row.Item.Id))
                    {
                        _items.SelectedIndex = i;
                        break;
                    }
            }
            _mesh?.Poke();
        }
        catch (Exception error) { if (!IsDisposed) SetStatus("Не удалось сохранить предмет. " + Explain(error)); }
        finally { if (!IsDisposed) Busy(false); }
    }

    private void PrintLabel()
    {
        if (_boxList.SelectedItem is not BoxRow row) return;
        using var dialog = new LabelDialog(row.Box, _width, _height, _palette);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        (_width, _height) = (dialog.LabelWidth, dialog.LabelHeight);
        try { LabelPrint.Print(this, row.Box, _width, _height); }
        catch (Exception error) { MessageBox.Show(this, error.Message, "Печать не запущена", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }
}
