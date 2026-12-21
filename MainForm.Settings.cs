namespace VideoWall115;

internal sealed record WallGridSettings(bool Automatic, int Columns, int Rows, bool DefaultMuted = false,
    int PortraitColumns = 1, int PortraitRows = 3, string[]? DisplayOrder = null,
    bool AutoPlayCloudDownloads = false, bool PromptMoveCloudVideo = false, bool PromptRenameCloudVideo = false)
{
    internal bool Valid => ValidGrid(Columns, Rows) && ValidGrid(PortraitColumns, PortraitRows);
    internal static bool ValidGrid(int columns, int rows) =>
        columns is >= 1 and <= 6 && rows is >= 1 and <= 6 && columns * rows <= 12;
    internal int Capacity => Automatic ? 6 : Columns * Rows;
    internal int CapacityOn(bool portrait) => portrait ? PortraitColumns * PortraitRows : Capacity;
    internal (int Columns, int Rows) Dimensions(bool portrait, int playerCount)
    {
        if (portrait)
            return (PortraitColumns, PortraitRows);
        if (!Automatic)
            return (Columns, Rows);
        var columns = playerCount <= 1 ? 1 : playerCount <= 4 ? 2 : 3;
        return (columns, Math.Max(1, (playerCount + columns - 1) / columns));
    }
}

internal sealed partial class MainForm
{
    private readonly LocalJsonFile<WallGridSettings> _gridFile;
    private WallGridSettings _gridSettings = new(true, 3, 2);
    private int CapacityFor(WallWindow wall) => _gridSettings.CapacityOn(wall.PortraitLayout);

    private sealed record DisplayOption(string Name, string Label)
    {
        public override string ToString() => Label;
    }

    private void OpenSettings()
    {
        using var dialog = new Form
        {
            Text = "设置", StartPosition = FormStartPosition.CenterParent,
            FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false,
            MinimizeBox = false, ShowInTaskbar = false, ClientSize = new Size(664, 504),
            AutoScaleDimensions = new SizeF(96, 96), AutoScaleMode = AutoScaleMode.Dpi,
            Font = Font, Icon = Icon, BackColor = Palette.Panel, ForeColor = Palette.Text,
        };
        var content = new Panel { Name = "SettingsContent", Dock = DockStyle.Fill, BackColor = Palette.Panel };
        var sidebar = new FlowLayoutPanel
        {
            Dock = DockStyle.Left, Width = 158, BackColor = Palette.Canvas,
            FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(12, 16, 12, 0),
        };
        dialog.Controls.Add(content);
        dialog.Controls.Add(sidebar);
        var wallPage = new Panel { Dock = DockStyle.Fill };
        var accountPage = new Panel { Dock = DockStyle.Fill, Visible = false };
        var aboutPage = new Panel { Dock = DockStyle.Fill, Visible = false };
        var shortcutsPage = BuildShortcutsPage(Title("快捷键"));
        var cleanupPage = BuildCleanupPage(Title("云下载清理"));
        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(24, 4, 24, 10), ColumnCount = 2, RowCount = 13,
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
        foreach (var height in new[] { 28, 29, 29, 24, 29, 29, 26, 84, 26, 26, 26, 26, 40 })
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, height));
        wallPage.Controls.Add(layout);
        wallPage.Controls.Add(Title("通用设置"));

        var login = Palette.Button("115 账号与自动登录", "115 账号与自动登录");
        login.Size = new Size(170, 36);
        login.Enabled = _loginStore != null;
        login.Click += (_, _) => OpenLoginSettings(dialog);
        var accountBody = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
            Padding = new Padding(24, 16, 24, 0),
        };
        accountBody.Controls.Add(new Label
        {
            Text = "账号和密码保存在 Windows 凭据管理器中。\n需要验证时，请在 115 页面手动完成。",
            AutoSize = true, Margin = new Padding(0, 0, 0, 22), ForeColor = Palette.Muted,
        });
        accountBody.Controls.Add(login);
        accountPage.Controls.Add(accountBody);
        accountPage.Controls.Add(Title("115 账号"));
        BuildAboutPage(aboutPage, Title("关于"));
        content.Controls.Add(wallPage);
        content.Controls.Add(accountPage);
        content.Controls.Add(aboutPage);
        content.Controls.Add(shortcutsPage);
        content.Controls.Add(cleanupPage);

        var save = Palette.Button("保存", "保存设置");
        var sections = new[] { ("通用", wallPage), ("账号", accountPage), ("云下载清理", cleanupPage),
            ("快捷键", shortcutsPage), ("关于", aboutPage) };
        foreach (var (name, page) in sections)
        {
            var button = Palette.Button(name, name);
            button.Size = new Size(132, 40);
            button.TextAlign = ContentAlignment.MiddleLeft;
            button.Padding = new Padding(10, 0, 0, 0);
            button.Tag = page;
            button.Margin = new Padding(0, 0, 0, 5);
            button.Click += (_, _) => SelectPage(page);
            sidebar.Controls.Add(button);
        }
        var automatic = new CheckBox
        {
            Text = "横屏自动排列", Checked = _gridSettings.Automatic, Dock = DockStyle.Fill,
        };
        layout.Controls.Add(automatic, 0, 0);
        layout.SetColumnSpan(automatic, 2);
        var columns = AddNumber("横屏列数", 1, _gridSettings.Columns);
        var rows = AddNumber("横屏行数", 2, _gridSettings.Rows);
        var hint = new Label { Dock = DockStyle.Fill, ForeColor = Palette.Muted, TextAlign = ContentAlignment.MiddleLeft };
        layout.Controls.Add(hint, 0, 3);
        layout.SetColumnSpan(hint, 2);
        var portraitColumns = AddNumber("竖屏列数", 4, _gridSettings.PortraitColumns);
        var portraitRows = AddNumber("竖屏行数", 5, _gridSettings.PortraitRows);

        var priorityLabel = new Label { Text = "显示器优先级（从上往下）", Dock = DockStyle.Fill,
            TextAlign = ContentAlignment.MiddleLeft };
        layout.Controls.Add(priorityLabel, 0, 6);
        layout.SetColumnSpan(priorityLabel, 2);
        var priorities = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false,
            BackColor = Palette.Canvas, ForeColor = Palette.Text, AccessibleName = priorityLabel.Text };
        foreach (var screen in OrderedWallDisplays())
        {
            var number = screen.DeviceName.Split("DISPLAY", StringSplitOptions.None).Last();
            var direction = IsPortrait(screen) ? "竖屏" : "横屏";
            priorities.Items.Add(new DisplayOption(screen.DeviceName,
                $"显示器 {number} · {direction} · {screen.Bounds.Width} × {screen.Bounds.Height}"));
        }
        priorities.SelectedIndex = priorities.Items.Count > 0 ? 0 : -1;
        layout.Controls.Add(priorities, 0, 7);
        var reorder = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown };
        foreach (var (label, offset) in new[] { ("上移", -1), ("下移", 1) })
        {
            var button = Palette.Button(label, label);
            button.Size = new Size(72, 30);
            button.Enabled = priorities.Items.Count > 1;
            button.Click += (_, _) =>
            {
                var from = priorities.SelectedIndex;
                var to = from + offset;
                if (from < 0 || to < 0 || to >= priorities.Items.Count)
                    return;
                var display = priorities.Items[from];
                priorities.Items.RemoveAt(from);
                priorities.Items.Insert(to, display);
                priorities.SelectedIndex = to;
            };
            reorder.Controls.Add(button);
        }
        layout.Controls.Add(reorder, 1, 7);
        var defaultMuted = new CheckBox
        {
            Text = "启动播放时默认静音", Checked = _gridSettings.DefaultMuted, Dock = DockStyle.Fill,
        };
        layout.Controls.Add(defaultMuted, 0, 8);
        layout.SetColumnSpan(defaultMuted, 2);
        var autoPlayCloud = new CheckBox
        {
            Text = "云下载成功后自动播放", Checked = _gridSettings.AutoPlayCloudDownloads, Dock = DockStyle.Fill,
        };
        layout.Controls.Add(autoPlayCloud, 0, 9);
        layout.SetColumnSpan(autoPlayCloud, 2);
        var promptRenameCloudVideo = new CheckBox
        {
            Text = "下载成功后是否触发重命名视频文件", Checked = _gridSettings.PromptRenameCloudVideo, Dock = DockStyle.Fill,
        };
        layout.Controls.Add(promptRenameCloudVideo, 0, 10);
        layout.SetColumnSpan(promptRenameCloudVideo, 2);
        var promptMoveCloudVideo = new CheckBox
        {
            Text = "下载成功后是否触发移动视频文件", Checked = _gridSettings.PromptMoveCloudVideo, Dock = DockStyle.Fill,
        };
        layout.Controls.Add(promptMoveCloudVideo, 0, 11);
        layout.SetColumnSpan(promptMoveCloudVideo, 2);

        var cancel = Palette.Button("取消", "关闭设置");
        cancel.DialogResult = DialogResult.Cancel;
        var footer = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(3, 0, 3, 0),
        };
        save.Size = cancel.Size = new Size(80, 30);
        footer.Controls.Add(cancel);
        footer.Controls.Add(save);
        layout.Controls.Add(footer, 0, 12);
        layout.SetColumnSpan(footer, 2);
        dialog.CancelButton = cancel;
        automatic.CheckedChanged += (_, _) => Refresh();
        columns.ValueChanged += (_, _) => Refresh();
        rows.ValueChanged += (_, _) => Refresh();
        portraitColumns.ValueChanged += (_, _) => Refresh();
        portraitRows.ValueChanged += (_, _) => Refresh();
        save.Click += (_, _) =>
        {
            if (SaveWallGrid(ReadGrid()))
                dialog.DialogResult = DialogResult.OK;
            else
                hint.Text = "设置写入失败，请重试。";
        };
        Refresh();
        SelectPage(wallPage);
        dialog.ShowDialog(this);

        void SelectPage(Panel page)
        {
            foreach (var (_, section) in sections)
                section.Visible = section == page;
            foreach (Button button in sidebar.Controls)
                button.BackColor = button.Tag == page ? Palette.ButtonFill : Palette.Canvas;
            dialog.AcceptButton = page == wallPage ? save : null;
        }

        Label Title(string title) => new()
        {
            Text = title, Dock = DockStyle.Top, Height = 65, Padding = new Padding(24, 12, 0, 0),
            Font = new Font(Font.FontFamily, 16, FontStyle.Bold), TextAlign = ContentAlignment.MiddleLeft,
        };

        NumericUpDown AddNumber(string title, int row, int value)
        {
            var number = new NumericUpDown { Minimum = 1, Maximum = 6, Value = value, Width = 90 };
            number.AccessibleName = title;
            layout.Controls.Add(new Label
            {
                Text = title, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
            }, 0, row);
            layout.Controls.Add(number, 1, row);
            return number;
        }

        WallGridSettings ReadGrid()
        {
            var order = priorities.Items.OfType<DisplayOption>().Select(display => display.Name)
                .Concat(_gridSettings.DisplayOrder ?? []).Distinct().ToArray();
            var grid = new WallGridSettings(automatic.Checked, (int)columns.Value, (int)rows.Value,
                defaultMuted.Checked, (int)portraitColumns.Value, (int)portraitRows.Value, order,
                autoPlayCloud.Checked, promptMoveCloudVideo.Checked, promptRenameCloudVideo.Checked);
            return grid.Automatic && !WallGridSettings.ValidGrid(grid.Columns, grid.Rows)
                ? grid with { Columns = 3, Rows = 2 } : grid;
        }

        void Refresh()
        {
            columns.Enabled = rows.Enabled = !automatic.Checked;
            var grid = ReadGrid();
            save.Enabled = grid.Valid;
            hint.Text = grid.Valid ? $"横屏 {grid.Capacity} 路 · 竖屏 {grid.CapacityOn(true)} 路 · 总计最多 12 路"
                : "每面墙的行列乘积最多为 12。";
        }
    }

    private void BuildAboutPage(Panel page, Label title)
    {
        var details = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(24, 4, 18, 8),
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true,
        };
        var logo = new PictureBox
        {
            Size = new Size(76, 76), SizeMode = PictureBoxSizeMode.Zoom,
            Image = Branding.LoadLogo(), Margin = new Padding(0, 0, 0, 8),
        };
        logo.Disposed += (_, _) => logo.Image?.Dispose();
        details.Controls.Add(logo);
        AddLine("115 视频墙", Palette.Text);
        AddLine("为 115 网盘提供多路视频浏览和独立播放窗口。", Palette.Muted);
        AddLine($"版本 {Branding.Version}    ·    2026-11-22", Palette.Text);
        AddLine("作者  社长（ME 社 / Massive Electric）", Palette.Text);
        AddLine("联系邮箱  363535896@qq.com", Palette.Text);
        AddLine("微信公众号  me_shebak", Palette.Text);
        var actions = new FlowLayoutPanel { AutoSize = true, Margin = Padding.Empty, WrapContents = false };
        AddButton("复制联系邮箱", () => Clipboard.SetText("363535896@qq.com"));
        AddButton("打开诊断日志", () =>
        {
            if (_log.DirectoryPath is { } path)
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        });
        details.Controls.Add(actions);
        page.Controls.Add(details);
        page.Controls.Add(title);

        void AddLine(string text, Color color) => details.Controls.Add(new Label
        {
            Text = text, ForeColor = color, AutoSize = true, Margin = new Padding(0, 0, 0, 8),
        });
        void AddButton(string label, Action click)
        {
            var button = Palette.Button(label, label);
            button.AutoSize = true;
            button.Height = 29;
            button.Click += (_, _) => click();
            actions.Controls.Add(button);
        }
    }

    internal bool SaveWallGrid(WallGridSettings settings)
    {
        if (!settings.Valid || !_gridFile.TryWrite(settings))
            return false;
        var layoutChanged = (_gridSettings.Automatic, _gridSettings.Columns, _gridSettings.Rows,
                             _gridSettings.PortraitColumns, _gridSettings.PortraitRows) !=
                            (settings.Automatic, settings.Columns, settings.Rows, settings.PortraitColumns, settings.PortraitRows);
        if (!settings.PromptMoveCloudVideo && !settings.PromptRenameCloudVideo)
        {
            if (!settings.AutoPlayCloudDownloads)
                CancelCloudPlayback();
            CancelCloudMoves();
        }
        _gridSettings = settings;
        if (!layoutChanged)
            return true;

        foreach (var wall in _walls.ToArray())
            ReflowWall(wall, Screen.FromRectangle(wall.Bounds));
        _log.Write("wall_grid_changed", new { settings.Automatic, settings.Columns, settings.Rows, walls = _walls.Count });
        return true;
    }
}
