namespace VideoWall115;

internal sealed partial class MainForm
{
    private CancellationTokenSource? _cloudPlayback;
    private static readonly TimeSpan PlaybackWait = TimeSpan.FromMinutes(12);
    private readonly HashSet<string> _pendingCloudPlayers = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _claimedDownloads = new();
    private sealed record PlaybackSnapshot(string? Root, HashSet<string>? Existing);

    private async Task<PlaybackSnapshot> SnapshotPlaybackAsync(BrowserPane pane, string? root, CancellationToken stopped)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopped);
            timeout.CancelAfter(TimeSpan.FromSeconds(4));
            var client = new CloudCleanupClient(pane.Core, _site, _log);
            root ??= await client.DownloadRootAsync(timeout.Token);
            if (root != null && await client.RecentDownloadsAsync(root, timeout.Token) is { } entries)
                return new(root, entries.Select(file => file.Id).ToHashSet());
        }
        catch (Exception ex) when (IsCleanupError(ex)) { }
        if (!stopped.IsCancellationRequested)
            _log.Write("cloud_playback_snapshot_unavailable");
        return new(root, null);
    }

    private void CancelCloudPlayback()
    {
        _cloudPlayback?.Cancel();
        _cloudPlayback?.Dispose();
        _cloudPlayback = null;
        _claimedDownloads.Clear();
    }

    private async Task ObserveCloudPlaybackAsync(BrowserPane pane, string hash, string? receiptHash,
        PlaybackSnapshot snapshot, bool autoPlay, bool promptRename, bool promptMove, Task? automaticCleanup,
        CancellationToken stopped)
    {
        var protocol = hash.Length == 32 ? "ed2k" : "magnet";
        var reason = "waiting_for_file";
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopped);
        timeout.CancelAfter(PlaybackWait);
        var cancellation = timeout.Token;
        try
        {
            var client = new CloudCleanupClient(pane.Core, _site, _log);
            var root = snapshot.Root;
            string? selectedId = null;
            CloudFile? previous = null;
            string? lastReason = null;
            _log.Write("cloud_playback_waiting", new { protocol, firstPage = snapshot.Existing != null });
            for (var attempt = 0; ; attempt++)
            {
                autoPlay &= _gridSettings.AutoPlayCloudDownloads;
                promptRename &= _gridSettings.PromptRenameCloudVideo;
                promptMove &= _gridSettings.PromptMoveCloudVideo;
                if (!autoPlay && !promptRename && !promptMove)
                    return;
                if (attempt > 0)
                {
                    if (reason != lastReason)
                        _log.Write("cloud_playback_pending", new { protocol, reason, attempt });
                    lastReason = reason;
                    await Task.Delay(attempt switch { 1 => 500, 2 => 1000, < 8 => 2000, _ => 10000 }, cancellation);
                }
                root ??= await client.DownloadRootAsync(cancellation);
                if (root == null || await client.RecentDownloadsAsync(root, cancellation) is not { } recent)
                {
                    reason = "first_page_unavailable";
                    continue;
                }
                CloudFile? target;
                if (selectedId != null)
                {
                    target = recent.FirstOrDefault(file => file.Id == selectedId);
                }
                else if (snapshot.Existing is { } existing)
                {
                    // Keep 115's mixed, descending modification order. Never play the previous top row.
                    var now = Environment.TickCount64;
                    foreach (var pair in _claimedDownloads.Where(pair => now - pair.Value > PlaybackWait.TotalMilliseconds).ToArray())
                        _claimedDownloads.Remove(pair.Key);
                    target = recent.FirstOrDefault(file => !existing.Contains(file.Id) &&
                        !_claimedDownloads.ContainsKey(file.Id) && (file.IsFolder || CloudCleanupClient.IsVideo(file)));
                }
                else
                {
                    // If the first page was unavailable before submission, require an exact task match.
                    var task = await client.FindTaskAsync(hash, cancellation, receiptHash);
                    target = task == null || task.InProgress ? null : recent.FirstOrDefault(file =>
                        task.PickCode != null ? file.PickCode == task.PickCode : file.Id == task.EntryId);
                }
                if (target == null)
                {
                    reason = "waiting_for_file";
                    previous = null;
                    continue;
                }
                cancellation.ThrowIfCancellationRequested();
                if (selectedId == null)
                {
                    if (!_claimedDownloads.TryAdd(target.Id, Environment.TickCount64))
                    {
                        reason = "already_matched";
                        break;
                    }
                    selectedId = target.Id;
                    _log.Write("cloud_playback_matched", new { protocol, folder = target.IsFolder,
                        source = snapshot.Existing == null ? "task" : "first_page" });
                }
                var files = await client.PlaybackFilesAsync(target, cancellation);
                if (files == null)
                {
                    previous = null;
                    reason = "inventory_unavailable";
                    continue;
                }
                var video = files.Where(CloudCleanupClient.IsVideo).MaxBy(file => file.Size);
                if (video == null)
                {
                    reason = "no_video";
                    if (!target.IsFolder || (files.Length > 0 && attempt >= 6))
                        break;
                    previous = null;
                    continue;
                }
                var address = _site.PlayerForCode(video.PickCode);
                if (video.Size is not > 0 || autoPlay && address == null)
                {
                    previous = null;
                    reason = "video_not_ready";
                    continue;
                }
                // Wait for folder contents to settle so a small preview is not selected during transfer.
                if (target.IsFolder && previous != video)
                {
                    previous = video;
                    reason = "awaiting_stable_file";
                    continue;
                }
                while (_bossHidden)
                    await Task.Delay(500, cancellation);
                cancellation.ThrowIfCancellationRequested();
                if (autoPlay && _gridSettings.AutoPlayCloudDownloads && address != null)
                {
                    if (_players.Any(player => PlayerAddress(player) == address) || !_pendingCloudPlayers.Add(address))
                        _log.Write("cloud_playback_skipped", new { protocol, reason = "already_open" });
                    else
                    {
                        try
                        {
                            if (await OpenDirectAsync(address, autoPlay: true))
                                _log.Write("cloud_playback_opened", new { protocol, folder = target.IsFolder });
                            else
                                _log.Write("cloud_playback_skipped", new { protocol, reason = "open_failed" });
                        }
                        finally { _pendingCloudPlayers.Remove(address); }
                    }
                }
                // Renaming or moving a direct child changes the inventory checked by automatic cleanup.
                // Give that job a bounded head start after playback. Never wait on a user confirmation.
                if ((promptRename || promptMove) && target.IsFolder && video.ParentId == target.Id &&
                    automaticCleanup is { IsCompleted: false })
                {
                    const string waiting = "正在核对云下载清理结果，随后打开文件操作窗口。";
                    if (!_bossHidden)
                        ShowStatus(waiting);
                    await Task.WhenAny(automaticCleanup, Task.Delay(TimeSpan.FromSeconds(12), stopped));
                    if (!_closing && _status.Text == waiting)
                        ShowStatus("");
                    _log.Write("cloud_prompt_cleanup_wait", new { completed = automaticCleanup.IsCompleted });
                }
                if (!stopped.IsCancellationRequested)
                    QueueCloudPrompts(video, promptRename && _gridSettings.PromptRenameCloudVideo,
                        promptMove && _gridSettings.PromptMoveCloudVideo);
                return;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            if (stopped.IsCancellationRequested)
                reason = "cancelled";
        }
        catch (Exception ex) when (IsCleanupError(ex))
        {
            reason = ex.GetType().Name;
        }
        if (!_closing)
            _log.Write("cloud_playback_skipped", new { protocol, reason });
    }

    private async Task StartCloudPlayerAsync(BrowserPane pane, string address)
    {
        try
        {
            for (var attempt = 0; attempt < 80 && !_closing && !_bossHidden && !pane.IsDisposed; attempt++)
            {
                if (PlayerAddress(pane) == address && await pane.CommandAsync("play"))
                {
                    _log.Write("cloud_playback_requested", new { pane.Id });
                    return;
                }
                await Task.Delay(250);
            }
        }
        catch (Exception ex) when (IsCleanupError(ex)) { }
        if (!_closing && !pane.IsDisposed)
            _log.Write("cloud_playback_not_ready", new { pane.Id });
    }
}
