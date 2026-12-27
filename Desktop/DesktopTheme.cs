using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace BoxInventory.Windows;

internal enum ThemeMode { System, Light, Dark }
internal enum Tone { Text, Muted, Accent }

internal sealed record Palette(
    bool IsDark, Color Window, Color Surface, Color Field, Color Border, Color Text, Color Muted,
    Color Accent, Color OnAccent, Color Highlight, Color Hover, Color Success)
{
    internal static readonly Palette Light = new(false,
        C(0xF5F5FA), C(0xFFFFFF), C(0xF6F5FB), C(0xE2DFEA), C(0x242239), C(0x625E76),
        C(0x5443B8), C(0xFFFFFF), C(0xEEEAFC), C(0xF6F3FC), C(0x287960));

    internal static readonly Palette Dark = new(true,
        C(0x161624), C(0x1E1F31), C(0x24263B), C(0x373951), C(0xF3F1FC), C(0xB4B1CA),
        C(0xB8A9FF), C(0x20163E), C(0x35305C), C(0x292B42), C(0x80D4B2));

    private static Color C(int rgb) => Color.FromArgb((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);

    internal static Palette Resolve(ThemeMode mode)
    {
        if (SystemInformation.HighContrast)
            return new(false, SystemColors.Window, SystemColors.Window, SystemColors.Window,
                SystemColors.WindowText, SystemColors.WindowText, SystemColors.WindowText,
                SystemColors.Highlight, SystemColors.HighlightText, SystemColors.Control,
                SystemColors.Control, SystemColors.WindowText);
        if (mode == ThemeMode.Dark) return Dark;
        if (mode == ThemeMode.Light) return Light;
        try
        {
            using var colors = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            if (colors?.GetValue("AppsUseLightTheme") is int value && value == 0) return Dark;
        }
        catch (UnauthorizedAccessException) { }
        catch (System.Security.SecurityException) { }
        return Light;
    }

    internal Color Ink(Tone tone) => tone switch { Tone.Muted => Muted, Tone.Accent => Accent, _ => Text };
}

internal static class ThemeSettings
{
    private static readonly string DefaultFile = Path.Combine(Catalog.AppData, "appearance.txt");

    internal static ThemeMode Load(string? path = null)
    {
        try
        {
            return File.ReadAllText(path ?? DefaultFile).Trim() switch
            {
                nameof(ThemeMode.Dark) => ThemeMode.Dark,
                nameof(ThemeMode.Light) => ThemeMode.Light,
                _ => ThemeMode.System
            };
        }
        catch (IOException) { return ThemeMode.System; }
        catch (UnauthorizedAccessException) { return ThemeMode.System; }
    }

    internal static void Save(ThemeMode mode, string? path = null)
    {
        path ??= DefaultFile;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, mode.ToString());
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}

internal interface IThemeControl
{
    void UsePalette(Palette palette);
}

internal static class DesktopTheme
{
    internal static readonly Icon? AppIcon = LoadIcon();

    private static Icon? LoadIcon()
    {
        try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException
            or ArgumentException or System.ComponentModel.Win32Exception) { return null; }
    }

    internal static void Apply(Form window, Palette palette)
    {
        window.SuspendLayout();
        window.BackColor = palette.Window;
        ApplyToControls(window, palette);
        if (window.IsHandleCreated) ApplyTitleBar(window, palette);
        window.ResumeLayout(performLayout: true);
        window.Invalidate(invalidateChildren: true);
    }

    private static void ApplyToControls(Control parent, Palette palette)
    {
        foreach (Control child in parent.Controls)
        {
            if (child is IThemeControl themed) themed.UsePalette(palette);
            else if (child is TextBoxBase or UpDownBase)
            {
                child.BackColor = palette.Field;
                child.ForeColor = palette.Text;
            }
            else if (child is Label label)
                label.ForeColor = palette.Ink(label.Tag is Tone tone ? tone : Tone.Text);
            else child.ForeColor = palette.Text;

            ApplyToControls(child, palette);
        }
    }

    internal static void ApplyTitleBar(Form window, Palette palette)
    {
        if (SystemInformation.HighContrast) return;
        int dark = palette.IsDark ? 1 : 0;
        if (DwmSetWindowAttribute(window.Handle, 20, ref dark, sizeof(int)) != 0)
            DwmSetWindowAttribute(window.Handle, 19, ref dark, sizeof(int));
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        int caption = ColorTranslator.ToWin32(palette.Window);
        int text = ColorTranslator.ToWin32(palette.Text);
        DwmSetWindowAttribute(window.Handle, 35, ref caption, sizeof(int));
        DwmSetWindowAttribute(window.Handle, 36, ref text, sizeof(int));
    }

    internal static void ApplyMenu(ContextMenuStrip menu, Palette palette)
    {
        menu.BackColor = palette.Surface;
        menu.ForeColor = palette.Text;
        menu.ShowImageMargin = false;
        menu.Font = AppFonts.Body;
        menu.Renderer = new ToolStripProfessionalRenderer(new MenuColors(palette));
        foreach (ToolStripItem item in menu.Items) item.ForeColor = palette.Text;
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    private sealed class MenuColors(Palette palette) : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => palette.Surface;
        public override Color MenuBorder => palette.Border;
        public override Color MenuItemSelected => palette.Highlight;
        public override Color MenuItemBorder => palette.Highlight;
        public override Color SeparatorDark => palette.Border;
        public override Color SeparatorLight => palette.Border;
    }
}
