namespace VideoWall115;

internal sealed class BrowserLibraryWindow : BorderlessWindow
{
    private readonly BrowserDataStore _data;
    private readonly bool _bookmarks;
    private readonly DataGridView _pages = new()
    {
        Name = "LibraryPages", Dock = DockStyle.Fill, ReadOnly = true,
        AllowUserToAddRows = false, AllowUserToDeleteRows = false, AllowUserToResizeRows = false,
        MultiSelect = false, RowHeadersVisible = false, ColumnHeadersHeight = 36,
        ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        EnableHeadersVisualStyles = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
        BackgroundColor = Palette.Canvas, BorderStyle = BorderStyle.None,
        CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal,
        ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None, GridColor = Palette.Panel,
    };
    private readonly TextBox _search = new()
    {
        Name = "LibrarySearch", Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
        BackColor = Palette.ButtonFill, ForeColor = Palette.Text,
    };
    private readonly Label _count = new()
    {
        Dock = DockStyle.Right, Width = 105, ForeColor = Palette.Muted,
        TextAlign = ContentAlignment.MiddleRight,
    };
    private readonly Label _empty = new()
    {
        Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter,
        BackColor = Palette.Canvas, ForeColor = Palette.Muted, Visible = false,
    };
    private readonly Button _open;
    private readonly Button? _edit;
    private readonly Button _remove;

    internal BrowserPage? SelectedPage { get; private set; }
    internal event Action<BrowserPage>? OpenRequested;

    internal BrowserLibraryWindow(BrowserDataStore data, bool bookmarks)
    {
        _data = data;
        _bookmarks = bookmarks;
        Text = bookmarks ? "管理收藏" : "浏览历史";
        _search.PlaceholderText = bookmarks ? "搜索收藏标题或网址" : "搜索历史标题或网址";
        _search.AccessibleName = _search.PlaceholderText;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(850, 520);
        MinimumSize = new Size(560, 325);
        BackColor = Palette.Panel;
        ForeColor = Palette.Text;
        Font = new Font("Microsoft YaHei UI", 10);

        var header = new Panel { Dock = DockStyle.Top, Height = 50 };
        var title = new Label
        {
            Text = Text, Dock = DockStyle.Fill, Padding = new Padding(16, 0, 0, 0),
            TextAlign = ContentAlignment.MiddleLeft, Font = new Font(Font.FontFamily, 14, FontStyle.Bold),
        };
        header.Controls.Add(title);
        header.Controls.Add(CreateWindowButtons());
        MakeDraggable(title);

        var searchBar = new Panel { Dock = DockStyle.Top, Height = 49, Padding = new Padding(16, 7, 16, 8) };
        var searchSurface = new Panel
        {
            Dock = DockStyle.Fill, BackColor = Palette.ButtonFill, Padding = new Padding(11, 7, 12, 0),
        };
        searchSurface.Controls.Add(_search);
        searchBar.Controls.Add(searchSurface);
        searchBar.Controls.Add(_count);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 54, Padding = new Padding(12, 9, 12, 0) };
        _open = Add(actions, "打开", OpenSelected);
        if (bookmarks)
            _edit = Add(actions, "编辑收藏", EditSelected);
        _remove = Add(actions, bookmarks ? "移除收藏" : "删除这条", RemoveSelected);
        if (!bookmarks)
            Add(actions, "清空历史", ClearHistory);
        Add(actions, "关闭", Close);
        AcceptButton = _open;

        _pages.RowTemplate.Height = 41;
        _pages.DefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Palette.Canvas, ForeColor = Palette.Text,
            SelectionBackColor = Color.FromArgb(43, 69, 96), SelectionForeColor = Palette.Text,
            Padding = new Padding(10, 0, 6, 0),
        };
        _pages.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(20, 27, 36);
        _pages.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
        {
            BackColor = Palette.ButtonFill, ForeColor = Palette.Muted,
            SelectionBackColor = Palette.ButtonFill, SelectionForeColor = Palette.Muted,
            Padding = new Padding(10, 0, 6, 0),
        };
        AddColumn("页面", DataGridViewAutoSizeColumnMode.Fill, 69);
        AddColumn("网站", DataGridViewAutoSizeColumnMode.Fill, 31);
        AddColumn(bookmarks ? "收藏时间" : "访问时间", DataGridViewAutoSizeColumnMode.None, 157);
        _pages.SelectionChanged += (_, _) => UpdateButtons();
        _pages.CellDoubleClick += (_, e) => { if (e.RowIndex >= 0) OpenSelected(); };
        _pages.KeyDown += (_, e) =>
        {
            if (e.KeyCode is not (Keys.Delete or Keys.Enter))
                return;
            e.SuppressKeyPress = true;
            if (e.KeyCode == Keys.Delete)
                RemoveSelected();
            else
                OpenSelected();
        };
        _search.TextChanged += (_, _) => Populate();
        var results = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16, 0, 16, 0) };
        results.Controls.Add(_pages);
        results.Controls.Add(_empty);
        Controls.Add(results);
        Controls.Add(actions);
        Controls.Add(searchBar);
        Controls.Add(header);
        Shown += (_, _) => _search.Focus();
        Populate();

        void AddColumn(string label, DataGridViewAutoSizeColumnMode mode, int size)
        {
            var column = new DataGridViewTextBoxColumn
            {
                HeaderText = label, AutoSizeMode = mode, SortMode = DataGridViewColumnSortMode.NotSortable,
            };
            if (mode == DataGridViewAutoSizeColumnMode.Fill)
                column.FillWeight = size;
            else
                column.Width = size;
            _pages.Columns.Add(column);
        }
    }

    private static Button Add(FlowLayoutPanel parent, string label, Action action)
    {
        var button = Palette.Button(label, label);
        button.AutoSize = true;
        button.MinimumSize = new Size(82, 32);
        button.Click += (_, _) => action();
        parent.Controls.Add(button);
        return button;
    }

    private void Populate(string? selectedAddress = null)
    {
        var pages = _bookmarks ? _data.Bookmarks : _data.History;
        var search = _search.Text.Trim();
        _pages.SuspendLayout();
        try
        {
            _pages.Rows.Clear();
            foreach (var page in pages)
            {
                var uri = new Uri(page.Address);
                var name = string.IsNullOrWhiteSpace(page.Title) ? uri.Host : page.Title;
                if (search.Length > 0 && !name.Contains(search, StringComparison.OrdinalIgnoreCase) &&
                    !page.Address.Contains(search, StringComparison.OrdinalIgnoreCase))
                    continue;
                var index = _pages.Rows.Add(name, uri.Host, page.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
                var row = _pages.Rows[index];
                row.Tag = page;
                row.Cells[0].ToolTipText = name + "\n" + page.Address;
                row.Cells[1].ToolTipText = page.Address;
            }
            _pages.ClearSelection();
            var selected = _pages.Rows.Cast<DataGridViewRow>()
                .FirstOrDefault(row => row.Tag is BrowserPage page && page.Address == selectedAddress);
            if (selected != null)
            {
                _pages.CurrentCell = selected.Cells[0];
                selected.Selected = true;
            }
        }
        finally
        {
            _pages.ResumeLayout();
        }
        var count = _pages.Rows.Count;
        _count.Text = $"{count} 条记录";
        _empty.Visible = count == 0;
        if (count == 0)
            _empty.BringToFront();
        _empty.Text = search.Length > 0 ? "没有匹配的记录" : _bookmarks ? "还没有收藏" : "暂无浏览历史";
        UpdateButtons();
    }

    private BrowserPage? Current => _pages.SelectedRows.Count == 1
        ? _pages.SelectedRows[0].Tag as BrowserPage : null;

    private void UpdateButtons()
    {
        _open.Enabled = _remove.Enabled = Current != null;
        if (_edit != null)
            _edit.Enabled = _open.Enabled;
    }

    private void EditSelected()
    {
        if (!_bookmarks || Current is not { } page)
            return;
        using var editor = new BookmarkEditor(_data, page);
        if (editor.ShowDialog(this) == DialogResult.OK)
            Populate(editor.SavedAddress);
    }

    private void OpenSelected()
    {
        if (Current is not { } page)
            return;
        if (!_bookmarks)
        {
            OpenRequested?.Invoke(page);
            return;
        }
        SelectedPage = page;
        DialogResult = DialogResult.OK;
    }

    private void RemoveSelected()
    {
        if (Current is not { } page)
            return;
        if (_bookmarks)
            _data.RemoveBookmark(page.Address);
        else
            _data.RemoveVisit(page.Address);
        Populate();
    }

    private void ClearHistory()
    {
        if (MessageBox.Show(this, "清空浏览历史和最近关闭的标签？",
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            return;
        _data.ClearHistory();
        Populate();
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == Keys.Escape)
        {
            Close();
            return true;
        }
        if (keyData == (Keys.Control | Keys.F))
        {
            _search.Focus();
            _search.SelectAll();
            return true;
        }
        if (_bookmarks && keyData == Keys.F2)
        {
            EditSelected();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}
