namespace BoxInventory.Windows;

internal sealed class DeleteBoxDialog : ThemedDialog
{
    internal DeleteBoxDialog(Box box, string source, Palette palette)
        : base("Удаление коробки", new Size(500, 336), palette)
    {
        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(20, 12, 20, 18)
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 33));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 110));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.Absolute, 47));
        root.Controls.Add(CatalogWindow.Caption("Удалить коробку?", AppFonts.Brand), 0, 0);
        root.Controls.Add(CatalogWindow.Caption(source, AppFonts.Body, Tone.Muted), 0, 1);

        var card = new SurfacePanel { Padding = new Padding(15, 9, 15, 9), Margin = Padding.Empty };
        var details = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        details.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
        details.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        details.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        string id = "ID  " + box.Id[..8].ToUpperInvariant();
        long quantity = box.Items.Sum(item => (long)item.Quantity);
        int photos = box.Items.Count(item => item.Photo != null);
        details.Controls.Add(CatalogWindow.Caption(box.Name, AppFonts.Section), 0, 0);
        details.Controls.Add(CatalogWindow.Caption(box.Place.Length == 0 ? id : $"{id}   ·   {box.Place}",
            AppFonts.Small, Tone.Muted), 0, 1);
        string contents = box.Items.Count == 0 ? "Коробка пуста"
            : $"{box.Items.Count:N0} поз.   ·   {quantity:N0} шт.   ·   {photos:N0} фото";
        details.Controls.Add(CatalogWindow.Caption(contents, AppFonts.Strong), 0, 2);
        card.Controls.Add(details);
        root.Controls.Add(card, 0, 2);

        var warning = CatalogWindow.Caption("После синхронизации коробка и её содержимое исчезнут из каталога на всех устройствах. " +
            "QR-код больше не откроет коробку.\nОтменить удаление нельзя.", AppFonts.Body);
        warning.AutoEllipsis = false;
        root.Controls.Add(warning, 0, 3);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false,
            Padding = new Padding(0, 7, 0, 0), Margin = Padding.Empty
        };
        var cancel = new DeskButton("Отмена") { DialogResult = DialogResult.Cancel, TabIndex = 0 };
        var delete = new DeskButton("Удалить коробку", Glyph.Trash, primary: true)
            { DialogResult = DialogResult.OK, TabIndex = 1 };
        actions.Controls.Add(delete);
        actions.Controls.Add(cancel);
        root.Controls.Add(actions, 0, 4);
        Controls.Add(root);
        AcceptButton = CancelButton = cancel;
        ActiveControl = cancel;
        ApplyPalette(palette);
    }
}
