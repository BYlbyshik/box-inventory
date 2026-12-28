namespace BoxInventory.Windows;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        ApplicationConfiguration.Initialize();
        using var window = new CatalogWindow();
        if (WindowsInstaller.CompleteRestart()) Application.Run(window);
    }
}
