namespace VideoWall115;

internal sealed partial class MainForm
{
    private readonly LocalJsonFile<CleanupOptions> _cleanupFile;
    private readonly CancellationTokenSource _cleanupStopped = new();
    private readonly SemaphoreSlim _cleanupPreviewGate = new(1);
    private CleanupOptions _cleanupOptions = CleanupOptions.Default;
    private int _observedCleanups;

    private sealed record CleanupJob(
        CloudCleanupClient Client, string Hash, string RootId, HashSet<string> ExistingFolders, CleanupOptions Options);

    private async Task<CleanupJob?> SnapshotCleanupAsync(BrowserPane pane, string address)
    {
        var options = _cleanupOptions;
        if (options.Mode == CleanupMode.Off || _observedCleanups >= 8 ||
            CloudCleanupClient.HashOfMagnet(address) is not { } hash)
            return null;

        try
        {
            using var baseline = CancellationTokenSource.CreateLinkedTokenSource(_cleanupStopped.Token);
            baseline.CancelAfter(TimeSpan.FromSeconds(20));
            var cancellation = baseline.Token;
            var client = new CloudCleanupClient(pane.Core, _site, _log);
            var root = await client.DownloadRootAsync(cancellation);
            if (root != null)
            {
                var before = await client.ListAsync(root, "download_baseline", cancellation, foldersOnly: true);
                if (before != null)
                    return new CleanupJob(client, hash, root, before.Select(file => file.Id).ToHashSet(), options);
            }
            _log.Write("cloud_cleanup_skipped", new { reason = "baseline_unavailable",
                stage = root == null ? "root" : "download_baseline" });
        }
        catch (Exception ex) when (IsCleanupError(ex))
        {
            if (!_closing)
                _log.Write("cloud_cleanup_skipped", new { reason = "baseline_unavailable", type = ex.GetType().Name });
        }
        return null;
    }

    private async Task ObserveCleanupAsync(CleanupJob job)
    {
        _observedCleanups++;
        _log.Write("cloud_cleanup_waiting", new { mode = job.Options.Mode.ToString() });
        try
        {
            var cancellation = _cleanupStopped.Token;
            var until = DateTimeOffset.UtcNow.AddMinutes(12);
            var fastChecks = job.Options.Mode == CleanupMode.Automatic ? 4 : 0;
            CloudFile[]? previous = null;
            string? previousFolder = null;
            while (_cleanupOptions == job.Options && DateTimeOffset.UtcNow < until)
            {
                cancellation.ThrowIfCancellationRequested();
                var task = await job.Client.FindTaskAsync(job.Hash, cancellation);
                if (task?.EntryId != null && job.ExistingFolders.Contains(task.EntryId))
                {
                    _log.Write("cloud_cleanup_skipped", new { reason = "existing_folder" });
                    return;
                }
                var root = task?.EntryId == null ? null : await job.Client.ListAsync(job.RootId, "download_folder", cancellation,
                    onlyId: task.EntryId, foldersOnly: true);
                var folder = root?.SingleOrDefault(file => file.IsFolder && file.Id == task!.EntryId);
                var current = folder == null ? null : await job.Client.ListAsync(folder.Id, "task_inventory", cancellation);
                if (folder != null && current is { Length: > 0 } && previous != null &&
                    previousFolder == folder.Id && SameFiles(current, previous) &&
                    (task!.TransferComplete || job.Options.Mode == CleanupMode.Ask && !task.InProgress))
                {
                    await ReviewCleanupAsync(job, folder, current, cancellation);
                    return;
                }
                if (previousFolder != folder?.Id || previous == null && current != null)
                    _log.Write("cloud_cleanup_inventory", new { count = current?.Length, complete = task?.TransferComplete });
                previous = current;
                previousFolder = folder?.Id;
                await Task.Delay(TimeSpan.FromSeconds(fastChecks-- > 0 ? 1.5 : 4), cancellation);
            }
            _log.Write("cloud_cleanup_skipped", new { reason = "unconfirmed_or_settings_changed" });
        }
        catch (Exception ex) when (IsCleanupError(ex))
        {
            if (!_closing)
                _log.Write("cloud_cleanup_skipped", new { reason = "check_failed", type = ex.GetType().Name });
        }
        finally
        {
            _observedCleanups--;
        }
    }

    private async Task ReviewCleanupAsync(
        CleanupJob job, CloudFile folder, CloudFile[] inventory, CancellationToken cancellation)
    {
        var candidates = CloudCleanupClient.Candidates(inventory, job.Options);
        if (candidates.Length == 0 || candidates.Length > 100 ||
            candidates.Length >= inventory.Count(file => !file.IsFolder))
        {
            _log.Write("cloud_cleanup_skipped", new { reason = "no_safe_candidates", count = candidates.Length });
            return;
        }
        if (job.Options.Mode == CleanupMode.Ask)
        {
            await _cleanupPreviewGate.WaitAsync(cancellation);
            try
            {
                while (_bossHidden || Application.OpenForms.Cast<Form>().Any(form => form.Modal && form.Visible))
                    await Task.Delay(500, cancellation);
                if (_cleanupOptions != job.Options)
                    return;
                candidates = ConfirmCleanup(folder, candidates);
            }
            finally
            {
                _cleanupPreviewGate.Release();
            }
        }
        if (candidates.Length == 0 || _cleanupOptions != job.Options)
            return;

        var task = await job.Client.FindTaskAsync(job.Hash, cancellation);
        var root = await job.Client.ListAsync(job.RootId, "download_folder", cancellation,
            onlyId: folder.Id, foldersOnly: true);
        if (task?.EntryId != folder.Id || task.InProgress ||
            job.Options.Mode == CleanupMode.Automatic && !task.TransferComplete ||
            root?.Any(file => file == folder) != true ||
            await job.Client.ListAsync(folder.Id, "final_inventory", cancellation) is not { } final || !SameFiles(final, inventory))
        {
            _log.Write("cloud_cleanup_skipped", new { reason = "folder_changed" });
            return;
        }
        cancellation.ThrowIfCancellationRequested();
        if (_cleanupOptions != job.Options)
            return;
        var success = await job.Client.RecycleAsync(folder.Id, candidates, cancellation);
        _log.Write("cloud_cleanup_finished", new { success, count = candidates.Length });
        if (!_closing && !_bossHidden && (job.Options.Mode == CleanupMode.Ask || !success))
            ShowStatus(success ? $"云下载清理：已将 {candidates.Length} 个文件移入 115 回收站。"
                               : "云下载清理未能确认文件已移入回收站，请查看运行日志。");
    }

    private static bool SameFiles(CloudFile[] left, CloudFile[] right) =>
        left.Length == right.Length && left.ToHashSet().SetEquals(right);

    private static bool IsCleanupError(Exception error) => error is InvalidOperationException or
        System.Runtime.InteropServices.COMException or TimeoutException or OperationCanceledException or System.Text.Json.JsonException;

    private static string DisplaySize(long bytes) => bytes >= 1024 * 1024
        ? $"{bytes / (1024d * 1024):0.##} MB" : $"{bytes / 1024d:0.##} KB";

    private CloudFile[] ConfirmCleanup(CloudFile folder, CloudFile[] candidates)
    {
        using var dialog = new Form
        {
            Text = "云下载文件清理", StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(640, 390), BackColor = Palette.Panel, ForeColor = Palette.Text,
            ShowInTaskbar = false, MinimizeBox = false, Font = Font, Icon = Icon,
        };
        var header = new Label
        {
            Text = $"云下载  ›  {folder.Name}\n取消勾选要保留的文件。选中的文件将移入 115 回收站。",
            Dock = DockStyle.Top, Height = 56, Padding = new Padding(12, 8, 8, 0), AutoEllipsis = true,
        };
        var list = new ListView
        {
            View = View.Details, CheckBoxes = true, FullRowSelect = true, Dock = DockStyle.Fill,
            BackColor = Palette.Canvas, ForeColor = Palette.Text,
        };
        list.Columns.Add("候选文件", 465);
        list.Columns.Add("大小", 135);
        foreach (var file in candidates)
        {
            var item = new ListViewItem(file.Name) { Tag = file, Checked = true };
            item.SubItems.Add(DisplaySize(file.Size!.Value));
            list.Items.Add(item);
        }
        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Bottom, Height = 44, Padding = new Padding(4),
            FlowDirection = FlowDirection.RightToLeft,
        };
        var cancel = Palette.Button("跳过", "跳过本次清理");
        cancel.AutoSize = true;
        cancel.DialogResult = DialogResult.Cancel;
        var confirm = Palette.Button("移入回收站", "移入回收站");
        confirm.AutoSize = true;
        confirm.DialogResult = DialogResult.OK;
        actions.Controls.Add(cancel);
        actions.Controls.Add(confirm);
        dialog.Controls.Add(list);
        dialog.Controls.Add(actions);
        dialog.Controls.Add(header);
        dialog.CancelButton = cancel;
        return dialog.ShowDialog(this) == DialogResult.OK
            ? list.CheckedItems.Cast<ListViewItem>().Select(item => (CloudFile)item.Tag!).ToArray()
            : [];
    }

    internal bool SaveCleanupOptions(CleanupOptions options)
    {
        if (!options.Valid || !_cleanupFile.TryWrite(options))
            return false;
        _cleanupOptions = options;
        return true;
    }

    private Panel BuildCleanupPage(Label heading)
    {
        var page = new Panel { Dock = DockStyle.Fill };
        var body = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoScroll = true, WrapContents = false,
            FlowDirection = FlowDirection.TopDown, Padding = new Padding(24, 8, 12, 8),
        };
        var mode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 270, AccessibleName = "清理策略" };
        mode.Items.AddRange(["关闭", "每次询问", "无需询问，移入回收站"]);
        mode.SelectedIndex = (int)_cleanupOptions.Mode;
        var limit = new NumericUpDown
        {
            Minimum = 1, Maximum = 102400, Width = 115, Value = _cleanupOptions.LimitMb,
            AccessibleName = "低于此文件大小时列入清理",
        };
        var largest = new CheckBox
        {
            Text = "保留最大的一个视频", Checked = _cleanupOptions.KeepLargestVideo, AutoSize = true,
        };
        var extensions = new TextBox { Text = _cleanupOptions.ProtectedExtensions, Width = 310, MaxLength = 160,
            AccessibleName = "保留的扩展名" };
        var save = Palette.Button("保存清理规则", "保存清理规则");
        save.AutoSize = true;
        var status = new Label { AutoSize = true, ForeColor = Palette.Muted };
        save.Click += (_, _) =>
        {
            var options = new CleanupOptions((CleanupMode)mode.SelectedIndex, (int)limit.Value, largest.Checked, extensions.Text);
            status.Text = SaveCleanupOptions(options) ? "已保存。规则用于随后提交的新磁力任务。" : "规则保存失败。";
        };
        AddLabel("清理策略");
        body.Controls.Add(mode);
        AddLabel("仅清理小于此大小（MB）的文件");
        body.Controls.Add(limit);
        body.Controls.Add(largest);
        AddLabel("保留以下扩展名，以逗号分隔");
        body.Controls.Add(extensions);
        AddLabel("仅处理本软件新添加的磁力任务目录。", Palette.Muted);
        body.Controls.Add(save);
        body.Controls.Add(status);
        page.Controls.Add(body);
        page.Controls.Add(heading);
        return page;

        void AddLabel(string text, Color? color = null) => body.Controls.Add(new Label
        {
            Text = text, AutoSize = true, ForeColor = color ?? Palette.Text, Margin = new Padding(3, 5, 3, 2),
        });
    }
}
