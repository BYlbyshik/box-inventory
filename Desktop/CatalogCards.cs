namespace BoxInventory.Windows;

// Keep native button keyboard and accessibility behaviour for the three source choices.
internal sealed class SourceOption : Button, IThemeControl
{
    private readonly Glyph _glyph;
    private readonly string _description;
    private Palette _palette = Palette.Light;
    private bool _pointed;

    internal SourceOption(Glyph glyph, string title, string description)
    {
        _glyph = glyph;
        Text = AccessibleName = title;
        _description = AccessibleDescription = description;
        Dock = DockStyle.Fill;
        Margin = new Padding(0, 5, 0, 5);
        Cursor = Cursors.Hand;
        FlatStyle = FlatStyle.Flat;
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.UserPaint, true);
        BackColor = Color.Transparent;
        UseVisualStyleBackColor = false;
    }

    public void UsePalette(Palette palette) { _palette = palette; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        int Dp(int value) => (int)Math.Round(value * DeviceDpi / 96f);
        bool active = Enabled && (_pointed || Focused && ShowFocusCues);
        Artwork.Round(e.Graphics, new RectangleF(.5f, .5f, Width - 1f, Height - 1f), Dp(14),
            active ? _palette.Hover : _palette.Surface, active ? _palette.Accent : _palette.Border);
        int side = Dp(44), left = Dp(17);
        int top = (Height - side) / 2;
        Artwork.Round(e.Graphics, new Rectangle(left, top, side, side), Dp(12), _palette.Highlight);
        Artwork.Icon(e.Graphics, _glyph, new Rectangle(left + Dp(10), top + Dp(10), Dp(24), Dp(24)), _palette.Accent);
        left += side + Dp(16);
        int width = Math.Max(1, Width - left - Dp(42));
        TextRenderer.DrawText(e.Graphics, Text, AppFonts.Strong, new Rectangle(left, top, width, Dp(22)),
            Enabled ? _palette.Text : _palette.Muted, Artwork.Line | TextFormatFlags.NoPadding);
        TextRenderer.DrawText(e.Graphics, _description, AppFonts.Small, new Rectangle(left, top + Dp(23), width, Dp(20)),
            _palette.Muted, Artwork.Line | TextFormatFlags.NoPadding);
        Artwork.Icon(e.Graphics, Glyph.Next, new Rectangle(Width - Dp(35), (Height - Dp(18)) / 2, Dp(18), Dp(18)),
            active ? _palette.Accent : _palette.Muted);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _pointed = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _pointed = false; Invalidate(); }
}

internal sealed class BoxCode : Control, IThemeControl
{
    private ZXing.Common.BitMatrix? _code;
    private string? _id;
    private Palette _palette = Palette.Light;

    internal BoxCode()
    {
        Size = new Size(86, 86);
        Anchor = AnchorStyles.Left;
        Margin = Padding.Empty;
        TabStop = false;
        AccessibleName = "QR-код коробки. Открыть макет этикетки";
        AccessibleRole = AccessibleRole.Graphic;
        Cursor = Cursors.Hand;
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw, true);
        BackColor = Color.Transparent;
    }

    internal void Display(string? id)
    {
        if (id == _id) return;
        _id = id;
        _code = id == null ? null : LabelPrint.Code(id);
        Invalidate();
    }

    public void UsePalette(Palette palette) { _palette = palette; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (_code == null) return;
        int scale = Math.Min(Width - 2, Height - 2) / _code.Width;
        if (scale < 1) return;
        Artwork.Round(e.Graphics, new RectangleF(.5f, .5f, Width - 1f, Height - 1f), 10 * DeviceDpi / 96f,
            Color.White, _palette.Border);
        int left = (Width - _code.Width * scale) / 2;
        int top = (Height - _code.Height * scale) / 2;
        for (int y = 0; y < _code.Height; y++)
            for (int x = 0; x < _code.Width; x++)
                if (_code[x, y]) e.Graphics.FillRectangle(Brushes.Black, left + x * scale, top + y * scale, scale, scale);
    }
}
