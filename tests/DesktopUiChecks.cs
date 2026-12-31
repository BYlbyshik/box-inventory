using BoxInventory.Windows;

internal static class DesktopUiChecks
{
    internal static void Run()
    {
        // Use a dedicated WinForms thread without starting the app or opening a saved account.
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                foreach (var palette in new[] { Palette.Light, Palette.Dark })
                {
                    using var card = new SourceOption(Glyph.Cloud, "Cloud", "Open");
                    using var surface = new SurfacePanel();
                    using var button = new DeskButton("Refresh", primary: true);
                    surface.UsePalette(palette);
                    CheckCorners(card, palette, palette.Window);
                    CheckCorners(button, palette, palette.Window);
                    surface.Controls.Add(button);
                    CheckCorners(button, palette, palette.Surface);
                    CheckDeleteConfirmation(palette);
                }
                CheckViewport();
            }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) throw new InvalidOperationException("Windows UI regression", failure);
        Console.WriteLine("OK  Light and dark button corners, safe delete confirmation, selection and independent scroll position");
    }

    private static void CheckDeleteConfirmation(Palette palette)
    {
        var box = new Box(Guid.NewGuid().ToString(), "Кабели", "Полка 1",
            [new Item(Guid.NewGuid().ToString(), "USB", 3, "photo.jpg")]);
        using var dialog = new DeleteBoxDialog(box, "DocSpace", palette);
        if (dialog.CancelButton is not DeskButton { DialogResult: DialogResult.Cancel } cancel ||
            dialog.AcceptButton != cancel || dialog.ActiveControl != cancel)
            throw new InvalidOperationException("Enter and Escape must cancel deletion by default");

        static IEnumerable<Control> Descendants(Control root) =>
            root.Controls.Cast<Control>().SelectMany(child => Descendants(child).Prepend(child));
        var controls = Descendants(dialog).ToArray();
        var delete = controls.OfType<DeskButton>().Single(button => button.DialogResult == DialogResult.OK);
        string text = string.Join(" ", controls.OfType<Label>().Select(label => label.Text));
        foreach (string part in new[] { box.Name, box.Id[..8].ToUpperInvariant(), "DocSpace", "3 шт.", "1 фото", "QR-код" })
            if (!text.Contains(part)) throw new InvalidOperationException($"Delete confirmation is missing {part}");
        CheckCorners(delete, palette, palette.Window);
    }

    private static void CheckCorners(Button button, Palette palette, Color expected)
    {
        ((IThemeControl)button).UsePalette(palette);
        button.Size = new Size(240, 72);
        using var bitmap = new Bitmap(button.Width, button.Height);
        button.DrawToBitmap(bitmap, button.ClientRectangle);
        foreach (int x in new[] { 0, bitmap.Width - 1 })
            foreach (int y in new[] { 0, bitmap.Height - 1 })
                if (bitmap.GetPixel(x, y).ToArgb() != expected.ToArgb())
                    throw new InvalidOperationException($"Unexpected corner on {button.GetType().Name}");
    }

    private static void CheckViewport()
    {
        using var list = new InventoryList(boxes: false);
        list.Height = 5 * list.ItemHeight;
        list.CreateControl();
        static ItemRow Row(int n) => new(new Item(n.ToString(), $"Part {n}", 1, null));
        var rows = Enumerable.Range(1, 25).Select(Row).ToArray();
        list.ReplaceRows(rows, 1, false, row => row.Item.Id);
        list.ScrollTo(8);
        ItemRow[] updated = [Row(0), .. rows];
        list.ReplaceRows(updated, 2, true, row => row.Item.Id);
        if (!Equals(list.SelectedItem, rows[1]) || !Equals(list.Items[list.TopIndex], rows[8]))
            throw new InvalidOperationException("Inserting a row shifted the viewport or selection");
        list.SelectedIndexChanged += (_, _) => throw new InvalidOperationException("Unchanged rows were reset");
        list.ReplaceRows(updated, 2, true, row => row.Item.Id);
    }
}
