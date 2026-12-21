namespace VideoWall115;

internal sealed class BookmarkEditor : BorderlessWindow
{
    internal string? SavedAddress { get; private set; }

    internal BookmarkEditor(BrowserDataStore data, BrowserPage page)
    {
        Text = "编辑收藏";
        StartPosition = FormStartPosition.CenterParent;
        ShowInTaskbar = false;
        ClientSize = new Size(570, 266);
        MinimumSize = new Size(470, 266);
        BackColor = Palette.Panel;
        ForeColor = Palette.Text;
        Font = new Font("Microsoft YaHei UI", 10);

        var content = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(18, 0, 18, 0),
        };
        content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        foreach (var height in new[] { 45, 25, 37, 25, 37, 37, 42 })
            content.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        Controls.Add(content);
        var heading = Label("编辑收藏");
        heading.Font = new Font(Font.FontFamily, 14, FontStyle.Bold);
        content.Controls.Add(heading, 0, 0);
        MakeDraggable(heading);

        var title = Field("网页名称", "BookmarkTitle", page.Title, 200, 1);
        var address = Field("网站地址", "BookmarkAddress", page.Address, 4096, 3);
        var message = Label("支持 HTTP 和 HTTPS 网址。");
        message.ForeColor = Palette.Muted;
        message.Name = "BookmarkEditMessage";
        content.Controls.Add(message, 0, 5);
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, Padding = new Padding(0, 2, 0, 0),
        };
        var save = Palette.Button("保存", "保存收藏");
        save.Size = new Size(88, 32);
        var cancel = Palette.Button("取消", "取消编辑");
        cancel.Size = new Size(88, 32);
        cancel.DialogResult = DialogResult.Cancel;
        buttons.Controls.Add(save);
        buttons.Controls.Add(cancel);
        content.Controls.Add(buttons, 0, 6);
        AcceptButton = save;
        CancelButton = cancel;
        Shown += (_, _) => { title.Focus(); title.SelectAll(); };

        save.Click += (_, _) =>
        {
            var value = address.Text.Trim();
            var result = data.UpdateBookmark(page, value, title.Text);
            if (result == BookmarkEditResult.Saved)
            {
                SavedAddress = new Uri(value).AbsoluteUri;
                DialogResult = DialogResult.OK;
                return;
            }
            message.ForeColor = Color.FromArgb(255, 171, 175);
            message.Text = result switch
            {
                BookmarkEditResult.InvalidAddress => "请输入可收藏的 HTTP 或 HTTPS 网址。",
                BookmarkEditResult.DuplicateAddress => "这个地址已经收藏。",
                BookmarkEditResult.Missing => "这条收藏已被移除。",
                _ => "无法写入收藏，请重试。",
            };
        };

        TextBox Field(string caption, string name, string value, int maxLength, int row)
        {
            var label = Label(caption);
            label.ForeColor = Palette.Muted;
            content.Controls.Add(label, 0, row);
            var surface = new Panel
            {
                BackColor = Palette.ButtonFill, Dock = DockStyle.Fill, Padding = new Padding(10, 6, 10, 0),
            };
            var input = new TextBox
            {
                Name = name, AccessibleName = caption, Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
                BackColor = Palette.ButtonFill, ForeColor = Palette.Text, MaxLength = maxLength, Text = value,
            };
            surface.Controls.Add(input);
            content.Controls.Add(surface, 0, row + 1);
            return input;
        }

        static Label Label(string text) => new()
        {
            Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            Margin = Padding.Empty,
        };
    }
}
