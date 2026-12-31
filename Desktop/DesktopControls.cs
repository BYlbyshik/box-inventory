using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace BoxInventory.Windows;

internal static class AppFonts
{
    internal static readonly Font Body = new("Segoe UI", 10);
    internal static readonly Font Strong = new("Segoe UI", 10, FontStyle.Bold);
    internal static readonly Font Small = new("Segoe UI", 9);
    internal static readonly Font Section = new("Segoe UI", 13, FontStyle.Bold);
    internal static readonly Font Brand = new("Segoe UI", 17, FontStyle.Bold);
    internal static readonly Font Title = new("Segoe UI", 22, FontStyle.Bold);
}

internal enum Glyph
{
    None, Box, Search, Cloud, Refresh, Settings, Printer, Photo, Copy, Items, Add, Edit,
    Network, Folder, Next, Sort, Close, Expand, Pin, Trash
}

internal static class Artwork
{
    internal const TextFormatFlags Line = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis
        | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;

    // Flat WinForms buttons can skip the transparent background pass during WM_PAINT.
    // Always initialize the buffer, including the pixels outside the rounded border.
    internal static void ButtonBackground(Graphics canvas, Button button, Palette palette)
    {
        for (var parent = button.Parent; parent != null; parent = parent.Parent)
            if (parent is SurfacePanel panel)
            {
                canvas.Clear(panel.FillColor);
                return;
            }
        canvas.Clear(palette.Window);
    }

    internal static void Round(Graphics canvas, RectangleF bounds, float radius, Color fill, Color? stroke = null)
    {
        if (bounds.Width <= 1 || bounds.Height <= 1) return;
        using var shape = new GraphicsPath();
        float side = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
        shape.AddArc(bounds.Left, bounds.Top, side, side, 180, 90);
        shape.AddArc(bounds.Right - side, bounds.Top, side, side, 270, 90);
        shape.AddArc(bounds.Right - side, bounds.Bottom - side, side, side, 0, 90);
        shape.AddArc(bounds.Left, bounds.Bottom - side, side, side, 90, 90);
        shape.CloseFigure();
        var smoothing = canvas.SmoothingMode;
        canvas.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(fill);
        canvas.FillPath(brush, shape);
        if (stroke is { } edge)
        {
            using var pen = new Pen(edge);
            canvas.DrawPath(pen, shape);
        }
        canvas.SmoothingMode = smoothing;
    }

    internal static void Icon(Graphics canvas, Glyph icon, RectangleF bounds, Color color)
    {
        GraphicsState previous = canvas.Save();
        canvas.TranslateTransform(bounds.X, bounds.Y);
        canvas.ScaleTransform(bounds.Width / 24, bounds.Height / 24);
        canvas.SmoothingMode = SmoothingMode.AntiAlias;
        using var ink = new Pen(color, 1.65f)
        {
            LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round
        };
        switch (icon)
        {
            case Glyph.Box:
                canvas.DrawPolygon(ink, new PointF[] { new(3, 7.5f), new(12, 3.5f), new(21, 7.5f),
                    new(21, 16.5f), new(12, 20.5f), new(3, 16.5f) });
                canvas.DrawLines(ink, new PointF[] { new(3, 7.5f), new(12, 11.5f), new(21, 7.5f) });
                canvas.DrawLine(ink, 12, 11.5f, 12, 20.5f);
                canvas.DrawLine(ink, 7.5f, 5.5f, 16.5f, 9.5f);
                break;
            case Glyph.Search:
                canvas.DrawEllipse(ink, 4, 4, 11, 11);
                canvas.DrawLine(ink, 14, 14, 20, 20);
                break;
            case Glyph.Cloud:
                using (var cloud = new GraphicsPath())
                {
                    cloud.AddBezier(7, 18, 1, 18, 1, 10, 7, 10);
                    cloud.AddBezier(7, 10, 9, 3, 17, 4, 18, 11);
                    cloud.AddBezier(18, 11, 23, 11, 23, 18, 18, 18);
                    cloud.CloseFigure();
                    canvas.DrawPath(ink, cloud);
                }
                break;
            case Glyph.Refresh:
                canvas.DrawArc(ink, 4, 4, 16, 16, 35, 285);
                canvas.DrawLines(ink, new Point[] { new(20, 4), new(20, 9), new(15, 9) });
                break;
            case Glyph.Settings:
                canvas.DrawLine(ink, 4, 6, 8, 6);
                canvas.DrawLine(ink, 12, 6, 20, 6);
                canvas.DrawEllipse(ink, 8, 4, 4, 4);
                canvas.DrawLine(ink, 4, 12, 14, 12);
                canvas.DrawLine(ink, 18, 12, 20, 12);
                canvas.DrawEllipse(ink, 14, 10, 4, 4);
                canvas.DrawLine(ink, 4, 18, 7, 18);
                canvas.DrawLine(ink, 11, 18, 20, 18);
                canvas.DrawEllipse(ink, 7, 16, 4, 4);
                break;
            case Glyph.Printer:
                canvas.DrawLines(ink, new Point[] { new(7, 8), new(7, 3), new(17, 3), new(17, 8) });
                canvas.DrawLines(ink, new Point[] { new(7, 16), new(3, 16), new(3, 8), new(21, 8), new(21, 16), new(17, 16) });
                canvas.DrawRectangle(ink, 7, 13, 10, 8);
                canvas.DrawLine(ink, 17, 11, 18, 11);
                break;
            case Glyph.Photo:
                canvas.DrawRectangle(ink, 3, 4, 18, 16);
                canvas.DrawEllipse(ink, 7, 7, 3, 3);
                canvas.DrawLines(ink, new Point[] { new(3, 17), new(9, 12), new(13, 16), new(17, 11), new(21, 15) });
                break;
            case Glyph.Copy:
                canvas.DrawRectangle(ink, 8, 8, 12, 12);
                canvas.DrawLines(ink, new Point[] { new(4, 16), new(4, 4), new(16, 4) });
                break;
            case Glyph.Items:
                canvas.DrawRectangle(ink, 5, 4, 14, 16);
                canvas.DrawLine(ink, 9, 9, 15, 9);
                canvas.DrawLine(ink, 9, 13, 15, 13);
                canvas.DrawLine(ink, 9, 17, 12, 17);
                break;
            case Glyph.Add:
                canvas.DrawLine(ink, 5, 12, 19, 12);
                canvas.DrawLine(ink, 12, 5, 12, 19);
                break;
            case Glyph.Edit:
                canvas.DrawPolygon(ink, new Point[] { new(4, 15), new(16, 3), new(21, 8), new(9, 20), new(3, 21) });
                canvas.DrawLine(ink, 14, 5, 19, 10);
                break;
            case Glyph.Trash:
                canvas.DrawLine(ink, 3, 6, 21, 6);
                canvas.DrawLines(ink, new Point[] { new(9, 6), new(9, 3), new(15, 3), new(15, 6) });
                canvas.DrawLines(ink, new Point[] { new(5, 6), new(6, 21), new(18, 21), new(19, 6) });
                canvas.DrawLine(ink, 10, 10, 10, 17);
                canvas.DrawLine(ink, 14, 10, 14, 17);
                break;
            case Glyph.Network:
                canvas.DrawRectangle(ink, 9, 3, 6, 5);
                canvas.DrawRectangle(ink, 3, 16, 6, 5);
                canvas.DrawRectangle(ink, 15, 16, 6, 5);
                canvas.DrawLine(ink, 12, 8, 12, 12);
                canvas.DrawLines(ink, new Point[] { new(6, 16), new(6, 12), new(18, 12), new(18, 16) });
                break;
            case Glyph.Folder:
                canvas.DrawPolygon(ink, new Point[] { new(3, 5), new(10, 5), new(12, 8), new(21, 8), new(21, 19), new(3, 19) });
                break;
            case Glyph.Next:
                canvas.DrawLines(ink, new Point[] { new(9, 5), new(16, 12), new(9, 19) });
                break;
            case Glyph.Sort:
                canvas.DrawLine(ink, 3, 6, 13, 6);
                canvas.DrawLine(ink, 3, 11, 10, 11);
                canvas.DrawLine(ink, 3, 16, 7, 16);
                canvas.DrawLine(ink, 17, 4, 17, 20);
                canvas.DrawLines(ink, new Point[] { new(13, 16), new(17, 20), new(21, 16) });
                break;
            case Glyph.Close:
                canvas.DrawLine(ink, 6, 6, 18, 18);
                canvas.DrawLine(ink, 6, 18, 18, 6);
                break;
            case Glyph.Expand:
                canvas.DrawLines(ink, new Point[] { new(4, 10), new(4, 4), new(10, 4) });
                canvas.DrawLines(ink, new Point[] { new(14, 4), new(20, 4), new(20, 10) });
                canvas.DrawLines(ink, new Point[] { new(4, 14), new(4, 20), new(10, 20) });
                canvas.DrawLines(ink, new Point[] { new(14, 20), new(20, 20), new(20, 14) });
                break;
            case Glyph.Pin:
                canvas.DrawArc(ink, 5, 3, 14, 14, 37, -254);
                canvas.DrawLines(ink, new PointF[] { new(6.4f, 14.2f), new(12, 21), new(17.6f, 14.2f) });
                canvas.DrawEllipse(ink, 10, 8, 4, 4);
                break;
        }
        canvas.Restore(previous);
    }
}

internal class SurfacePanel : Panel, IThemeControl
{
    private Palette _palette = Palette.Light;
    private readonly bool _field;
    internal Color FillColor => _field ? _palette.Field : _palette.Surface;

    internal SurfacePanel(bool field = false)
    {
        _field = field;
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Color.Transparent;
        Dock = DockStyle.Fill;
    }

    public virtual void UsePalette(Palette palette) { _palette = palette; Invalidate(); }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        bool focused = _field && ContainsFocus;
        Artwork.Round(e.Graphics, new RectangleF(.5f, .5f, Width - 1f, Height - 1f), (_field ? 10f : 16f) * DeviceDpi / 96f,
            FillColor, focused ? _palette.Accent : _palette.Border);
    }
}

internal sealed class SearchField : SurfacePanel
{
    private readonly TextBox _editor;
    private Palette _palette = Palette.Light;

    internal SearchField(TextBox editor) : base(field: true)
    {
        _editor = editor;
        Margin = new Padding(0, 0, 0, 9);
        Cursor = Cursors.IBeam;
        TabStop = true;
        AccessibleName = "Поиск по каталогу";
        SetStyle(ControlStyles.Selectable, true);
        Controls.Add(_editor);
        _editor.Hide();
        _editor.TextChanged += (_, _) => UpdateEditor();
        _editor.LostFocus += (_, _) => UpdateEditor();
        _editor.GotFocus += (_, _) => Invalidate();
    }

    private int Scale(int value) => (int)Math.Round(value * DeviceDpi / 96f);

    public override void UsePalette(Palette palette)
    {
        _palette = palette;
        base.UsePalette(palette);
    }

    internal void FocusEditor()
    {
        _editor.Show();
        TabStop = false;
        _editor.Focus();
        Invalidate();
    }

    private void UpdateEditor()
    {
        bool show = _editor.Focused || _editor.TextLength > 0;
        _editor.Visible = show;
        TabStop = !show;
        PerformLayout();
        Invalidate();
    }

    protected override void OnEnter(EventArgs e)
    {
        base.OnEnter(e);
        if (!_editor.Visible) FocusEditor();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (OverClear(e.X)) _editor.Clear();
        FocusEditor();
    }

    private bool OverClear(int x) => _editor.TextLength > 0 && x >= Width - Scale(32);

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = OverClear(e.X) ? Cursors.Hand : Cursors.IBeam;
    }

    protected override void OnLayout(LayoutEventArgs e)
    {
        base.OnLayout(e);
        if (_editor == null) return;
        int left = Scale(34);
        _editor.SetBounds(left, Math.Max(0, (Height - _editor.PreferredHeight) / 2),
            Math.Max(1, Width - left - Scale(_editor.TextLength > 0 ? 32 : 9)), _editor.PreferredHeight);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        int side = Scale(17);
        Artwork.Icon(e.Graphics, Glyph.Search, new Rectangle(Scale(10), (Height - side) / 2, side, side), _palette.Muted);
        if (_editor.TextLength > 0)
            Artwork.Icon(e.Graphics, Glyph.Close, new Rectangle(Width - Scale(25), (Height - side) / 2, side, side), _palette.Muted);
        else if (!_editor.Focused)
        {
            int left = Scale(34);
            TextRenderer.DrawText(e.Graphics, Width >= Scale(260) ? "Коробка, предмет или ID" : "Поиск", AppFonts.Body,
                new Rectangle(left, 0, Math.Max(1, Width - left - Scale(8)), Height),
                _palette.Muted, Artwork.Line | TextFormatFlags.NoPadding);
        }
    }
}

internal sealed class GlyphView : Control, IThemeControl
{
    private Palette _palette = Palette.Light;
    private readonly Glyph _glyph;
    private readonly bool _tile;
    private readonly bool _solid;

    internal GlyphView(Glyph glyph, bool tile = false, bool solid = false)
    {
        _glyph = glyph;
        _tile = tile;
        _solid = solid;
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint, true);
        BackColor = Color.Transparent;
        TabStop = false;
        AccessibleRole = AccessibleRole.Graphic;
    }

    public void UsePalette(Palette palette) { _palette = palette; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        float side = Math.Min(Width, Height);
        if (side <= 1) return;
        float x = (Width - side) / 2, y = (Height - side) / 2;
        if (_tile) Artwork.Round(e.Graphics, new RectangleF(x, y, side, side), side * .24f,
            _solid ? _palette.Accent : _palette.Highlight);
        float iconSize = side * (_tile ? .54f : .89f);
        Artwork.Icon(e.Graphics, _glyph, new RectangleF((Width - iconSize) / 2, (Height - iconSize) / 2,
            iconSize, iconSize), _solid ? _palette.OnAccent : _tile ? _palette.Accent : _palette.Muted);
    }
}

internal sealed class DeskButton : Button, IThemeControl
{
    private Palette _palette = Palette.Light;
    private bool _pointed, _pressed, _chosen;
    private readonly bool _primary;
    private Glyph _glyph;
    private readonly bool _compact;

    internal DeskButton(string text, Glyph glyph = Glyph.None, bool primary = false, bool compact = false)
    {
        Text = text;
        _glyph = glyph;
        _primary = primary;
        _compact = compact;
        Font = AppFonts.Strong;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        FlatStyle = FlatStyle.Flat;
        SetStyle(ControlStyles.Opaque | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint, true);
        UseVisualStyleBackColor = false;
        Margin = new Padding(6, 0, 0, 0);
        Cursor = Cursors.Hand;
    }

    internal bool Chosen
    {
        get => _chosen;
        set { _chosen = value; Invalidate(); }
    }

    internal Glyph Icon
    {
        set { _glyph = value; Invalidate(); }
    }

    private int Scale(int value) => (int)Math.Round(value * DeviceDpi / 96f);

    public override Size GetPreferredSize(Size proposedSize)
    {
        int size = Text.Length == 0 ? 0 : TextRenderer.MeasureText(Text, Font).Width;
        int icon = _glyph == Glyph.None ? 0 : Scale(Text.Length == 0 ? 18 : 26);
        return new Size(Math.Max(Scale(36), size + icon + Scale(_compact ? 14 : 26)),
            Math.Max(Scale(_compact ? 34 : 40), Font.Height + Scale(12)));
    }

    public void UsePalette(Palette palette) { _palette = palette; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Artwork.ButtonBackground(e.Graphics, this, _palette);
        if (Width < 2 || Height < 2) return;
        Color ink = Enabled ? _primary ? _palette.OnAccent : _chosen ? _palette.Accent : _palette.Text : _palette.Muted;
        Color fill = !Enabled ? _palette.Field : _primary ? _palette.Accent :
            _pointed || _chosen ? _palette.Highlight : _palette.Surface;
        if (_glyph == Glyph.Trash && Enabled && !SystemInformation.HighContrast)
        {
            Color danger = _palette.IsDark ? Color.FromArgb(255, 168, 179) : Color.FromArgb(177, 32, 55);
            if (_primary) fill = danger;
            else ink = danger;
        }
        if (_primary && _pointed && Enabled) fill = ControlPaint.Dark(fill, .06f);
        if (_pressed && Enabled) fill = ControlPaint.Dark(fill, .12f);
        Color? edge = _primary && Enabled ? null : _chosen ? _palette.Accent : _palette.Border;
        if (Focused && ShowFocusCues) edge = _palette.Accent;
        Artwork.Round(e.Graphics, new RectangleF(.5f, .5f, Width - 1f, Height - 1f), Scale(9), fill, edge);
        if (Focused && ShowFocusCues)
            Artwork.Round(e.Graphics, new RectangleF(3, 3, Width - 6, Height - 6), Scale(7), fill, ink);
        int icon = _glyph == Glyph.None ? 0 : Scale(17);
        int gap = icon > 0 && Text.Length > 0 ? Scale(7) : 0;
        int textWidth = Text.Length > 0 ? TextRenderer.MeasureText(Text, Font, Size.Empty,
            TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width : 0;
        int left = Math.Max(4, (Width - icon - gap - textWidth) / 2);
        if (icon != 0) Artwork.Icon(e.Graphics, _glyph, new RectangleF(left, (Height - icon) / 2f, icon, icon), ink);
        if (textWidth > 0) TextRenderer.DrawText(e.Graphics, Text, Font,
            new Rectangle(left + icon + gap, 0, Math.Max(1, Width - left - icon - gap - 4), Height),
            ink, Artwork.Line | TextFormatFlags.NoPadding);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _pointed = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _pointed = _pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _pressed = e.Button == MouseButtons.Left; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }
}

internal sealed record BoxRow(Box Box)
{
    public override string ToString() => Box.Place.Length > 0 ? $"{Box.Name}, {Box.Place}" : Box.Name;
}

internal sealed record ItemRow(Item Item)
{
    public override string ToString() => $"{Item.Name}, {Item.Quantity} шт.";
}

internal sealed class InventoryList : ListBox, IThemeControl
{
    private const int WindowStyleIndex = -16;
    private const int VerticalScrollStyle = 0x00200000;
    private const int VerticalBar = 1;
    private readonly bool _boxes;
    private Palette _palette = Palette.Light;
    private int _wheelDelta;
    private int _hover = -1;
    internal string Query { get; set; } = "";

    internal event EventHandler? ViewportChanged;
    internal int VisibleRows => Math.Max(1, ClientSize.Height / Math.Max(1, ItemHeight));
    internal int LastTopIndex => Math.Max(0, Items.Count - VisibleRows);

    internal InventoryList(bool boxes)
    {
        _boxes = boxes;
        Dock = DockStyle.Fill;
        BorderStyle = BorderStyle.None;
        IntegralHeight = false;
        DrawMode = DrawMode.OwnerDrawFixed;
        Font = AppFonts.Body;
        AccessibleName = boxes ? "Коробки" : "Предметы";
        Cursor = Cursors.Hand;
        ItemHeight = Math.Min(255, Scale(_boxes ? 65 : 48));
    }

    private int Scale(int value) => (int)Math.Round(value * DeviceDpi / 96f);

    protected override CreateParams CreateParams
    {
        get
        {
            CreateParams parameters = base.CreateParams;
            parameters.Style &= ~VerticalScrollStyle;
            return parameters;
        }
    }

    internal void ScrollTo(int top)
    {
        if (Items.Count == 0) return;
        TopIndex = Math.Clamp(top, 0, LastTopIndex);
        UpdateViewport();
    }

    internal bool ReplacingRows { get; private set; }

    internal void ReplaceRows<T>(T[] rows, int selected, bool keepPosition, Func<T, string> id) where T : class
    {
        int previous = TopIndex;
        // Selection and the first visible row are independent when the user has scrolled.
        // Anchor by ID so an insert above the viewport does not shift the visible rows.
        string? anchor = keepPosition && previous >= 0 && previous < Items.Count ? id((T)Items[previous]) : null;
        bool sameRows = Items.Count == rows.Length && Items.Cast<T>().SequenceEqual(rows);
        if (sameRows && SelectedIndex == selected)
        {
            if (!keepPosition) Invalidate(); // Search highlighting can change without changing the rows.
            return;
        }

        ReplacingRows = true;
        BeginUpdate();
        try
        {
            if (!sameRows)
            {
                Items.Clear();
                Items.AddRange(rows);
            }
            SelectedIndex = selected;
            if (anchor != null && rows.Length > 0)
            {
                int index = Array.FindIndex(rows, row => id(row) == anchor);
                TopIndex = Math.Min(index >= 0 ? index : previous, LastTopIndex);
            }
        }
        finally
        {
            EndUpdate();
            ReplacingRows = false;
            UpdateViewport();
        }
    }

    internal void UpdateViewport()
    {
        if (IsHandleCreated && (GetWindowLong(Handle, WindowStyleIndex) & VerticalScrollStyle) != 0)
            ShowScrollBar(Handle, VerticalBar, false);
        ViewportChanged?.Invoke(this, EventArgs.Empty);
    }

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        _wheelDelta += e.Delta;
        int ticks = _wheelDelta / 120;
        _wheelDelta %= 120;
        int lines = SystemInformation.MouseWheelScrollLines;
        if (ticks != 0 && lines != 0) ScrollTo(TopIndex - ticks * (lines < 0 ? VisibleRows : lines));
        if (e is HandledMouseEventArgs handled) handled.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int index = IndexFromPoint(e.Location);
        if (_hover == index) return;
        _hover = index;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = -1;
        Invalidate();
    }

    protected override void OnSelectedIndexChanged(EventArgs e)
    {
        base.OnSelectedIndexChanged(e);
        if (!ReplacingRows) UpdateViewport();
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        UpdateViewport();
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongW", ExactSpelling = true)]
    private static extern int GetWindowLong(IntPtr window, int index);

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ShowScrollBar(IntPtr window, int bar, [MarshalAs(UnmanagedType.Bool)] bool show);

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        ItemHeight = Math.Min(255, Scale(_boxes ? 65 : 48));
        UpdateViewport();
    }

    public void UsePalette(Palette palette)
    {
        _palette = palette;
        BackColor = palette.Surface;
        ForeColor = palette.Text;
        Invalidate();
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        using var background = new SolidBrush(_palette.Surface);
        e.Graphics.FillRectangle(background, e.Bounds);
        if (e.Index < 0 || e.Index >= Items.Count) return;
        Rectangle tile = Rectangle.Inflate(e.Bounds, -Scale(2), -Scale(2));
        bool selected = (e.State & DrawItemState.Selected) != 0;
        if (selected)
            Artwork.Round(e.Graphics, tile, Scale(10), _palette.Highlight,
                Focused && ShowFocusCues ? _palette.Accent : null);
        else if (e.Index == _hover)
            Artwork.Round(e.Graphics, tile, Scale(10), _palette.Hover);
        if (Items[e.Index] is BoxRow box) DrawBox(e.Graphics, tile, box.Box, selected);
        if (Items[e.Index] is ItemRow item) DrawStock(e.Graphics, tile, item.Item, selected);
    }

    private void DrawBox(Graphics canvas, Rectangle tile, Box box, bool selected)
    {
        int left = tile.Left + Scale(9), side = Scale(36);
        int top = tile.Top + (tile.Height - side) / 2;
        Artwork.Round(canvas, new Rectangle(left, top, side, side), Scale(9), selected ? _palette.Accent : _palette.Field);
        Artwork.Icon(canvas, Glyph.Box, new Rectangle(left + Scale(8), top + Scale(8), Scale(20), Scale(20)),
            selected ? _palette.OnAccent : _palette.Muted);
        int start = left + side + Scale(10), width = Math.Max(1, tile.Right - start - Scale(7));
        int textTop = tile.Top + (tile.Height - Scale(43)) / 2;
        TextRenderer.DrawText(canvas, box.Name, AppFonts.Strong, new Rectangle(start, textTop, width, Scale(23)),
            _palette.Text, Artwork.Line | TextFormatFlags.NoPadding);
        string info = box.Place.Length > 0 ? $"{box.Place}  ·  {box.Items.Count} поз." : $"{box.Items.Count} поз.";
        TextRenderer.DrawText(canvas, info, AppFonts.Small, new Rectangle(start, textTop + Scale(23), width, Scale(18)),
            _palette.Muted, Artwork.Line | TextFormatFlags.NoPadding);
    }

    private void DrawStock(Graphics canvas, Rectangle tile, Item item, bool selected)
    {
        string quantity = item.Quantity.ToString();
        int chipWidth = Math.Max(Scale(33), TextRenderer.MeasureText(quantity, AppFonts.Small).Width + Scale(9));
        int chipHeight = Scale(24);
        int chipLeft = tile.Right - chipWidth - Scale(9), chipTop = tile.Top + (tile.Height - chipHeight) / 2;
        var chip = new Rectangle(chipLeft, chipTop, chipWidth, chipHeight);
        Artwork.Round(canvas, chip, Scale(7), selected ? _palette.Surface : _palette.Field);
        TextRenderer.DrawText(canvas, quantity, AppFonts.Small, chip, selected ? _palette.Accent : _palette.Text,
            Artwork.Line | TextFormatFlags.HorizontalCenter);
        int left = tile.Left + Scale(11), right = chipLeft - Scale(9);
        if (item.Photo != null)
        {
            int icon = Scale(16);
            right -= icon + Scale(9);
            Artwork.Icon(canvas, Glyph.Photo, new Rectangle(right, tile.Top + (tile.Height - icon) / 2, icon, icon), _palette.Muted);
        }
        bool matches = Query.Length > 0 && item.Name.Contains(Query, StringComparison.CurrentCultureIgnoreCase);
        TextRenderer.DrawText(canvas, item.Name, matches || selected ? AppFonts.Strong : AppFonts.Body,
            new Rectangle(left, tile.Top, Math.Max(1, right - left - Scale(3)), tile.Height),
            matches ? _palette.Accent : _palette.Text, Artwork.Line | TextFormatFlags.NoPadding);
        if (!selected)
        {
            using var line = new Pen(_palette.Border);
            canvas.DrawLine(line, left, tile.Bottom, tile.Right - Scale(9), tile.Bottom);
        }
    }
}

internal sealed class ScrollRail : Control, IThemeControl
{
    private readonly InventoryList _list;
    private Palette _palette = Palette.Light;
    private int _grabOffset;

    internal ScrollRail(InventoryList list)
    {
        _list = list;
        Dock = DockStyle.Right;
        Width = 12;
        TabStop = false;
        AccessibleRole = AccessibleRole.ScrollBar;
        AccessibleName = "Прокрутка списка";
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        _list.ViewportChanged += Redraw;
    }

    private int Scale(int value) => (int)Math.Round(value * DeviceDpi / 96f);

    public void UsePalette(Palette palette)
    {
        _palette = palette;
        BackColor = palette.Surface;
        Invalidate();
    }

    private void Redraw(object? sender, EventArgs e) => Invalidate();

    private Rectangle Track => new(Math.Max(1, Width / 2 - Scale(2)), Scale(5),
        Math.Max(2, Scale(4)), Math.Max(1, Height - Scale(10)));

    private Rectangle Thumb(Rectangle track)
    {
        int height = Math.Clamp((int)(track.Height * ((double)_list.VisibleRows / Math.Max(1, _list.Items.Count))),
            Math.Min(Scale(22), track.Height), track.Height);
        int topIndex = Math.Clamp(_list.TopIndex, 0, _list.LastTopIndex);
        int top = (int)Math.Round((track.Height - height) * (double)topIndex / Math.Max(1, _list.LastTopIndex));
        return new Rectangle(track.X, track.Y + top, track.Width, height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_list.LastTopIndex == 0) return;
        Rectangle track = Track;
        Artwork.Round(e.Graphics, track, Scale(2), _palette.Border);
        Artwork.Round(e.Graphics, Thumb(track), Scale(2), Capture ? _palette.Accent : _palette.Muted);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left || _list.LastTopIndex == 0) return;
        Rectangle thumb = Thumb(Track);
        _grabOffset = e.Y >= thumb.Top && e.Y <= thumb.Bottom ? e.Y - thumb.Top : thumb.Height / 2;
        Capture = true;
        MoveThumb(e.Y);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Capture) MoveThumb(e.Y);
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        Capture = false;
        Invalidate();
    }

    private void MoveThumb(int pointer)
    {
        Rectangle track = Track;
        int distance = track.Height - Thumb(track).Height;
        if (distance > 0) _list.ScrollTo((int)Math.Round((pointer - track.Top - _grabOffset)
            * (double)_list.LastTopIndex / distance));
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _list.ViewportChanged -= Redraw;
        base.Dispose(disposing);
    }
}
