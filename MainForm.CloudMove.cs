namespace VideoWall115;

internal sealed partial class MainForm
{
    private sealed record CloudPrompts(CloudFile Video, bool Rename, bool Move);
    private readonly Queue<CloudPrompts> _moveQueue = new();
    private CancellationTokenSource? _moveSession;
    private bool _processingMoves;
    private CloudMoveOverlay? _moveOverlay;

#if DEBUG
    internal CloudMoveOverlay? MoveOverlay => _moveOverlay;
#endif

    private void CancelCloudMoves()
    {
        _moveQueue.Clear();
        _moveSession?.Cancel();
        _moveSession?.Dispose();
        _moveSession = null;
    }

    private void QueueCloudPrompts(CloudFile video, bool rename, bool move)
    {
        if ((!rename && !move) || _closing || _environment == null || !CloudCleanupClient.IsVideo(video) ||
            !CloudCleanupClient.Id(video.Id) || video.Id == "0" || !CloudCleanupClient.Id(video.ParentId))
            return;
        _moveQueue.Enqueue(new(video, rename, move));
        _log.Write(rename ? "cloud_rename_queued" : "cloud_move_queued", new { waiting = _moveQueue.Count, move });
        if (!_processingMoves)
            _ = ProcessCloudMovesAsync();
    }

    private async Task ProcessCloudMovesAsync()
    {
        _processingMoves = true;
        try
        {
            while (!_closing && _moveQueue.TryDequeue(out var request))
            {
                var token = (_moveSession ??= new CancellationTokenSource()).Token;
                var renaming = request.Rename && _gridSettings.PromptRenameCloudVideo;
                try
                {
                    // Keep both prompts for one video together, even when more downloads finish.
                    await _cleanupPreviewGate.WaitAsync(token);
                    try
                    {
                        var video = request.Video;
                        if (renaming && _gridSettings.PromptRenameCloudVideo)
                        {
                            var result = await ShowCloudPromptAsync(video, true, token);
                            if (result == null)
                                continue;
                            video = result;
                        }
                        renaming = false;
                        if (request.Move && _gridSettings.PromptMoveCloudVideo)
                            await ShowCloudPromptAsync(video, false, token);
                    }
                    finally
                    {
                        _moveOverlay = null;
                        _cleanupPreviewGate.Release();
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception ex) when (IsCleanupError(ex) || ex is ArgumentException)
                {
                    if (!_closing)
                    {
                        _log.Write(renaming ? "cloud_rename_failed" : "cloud_move_failed", new { type = ex.GetType().Name });
                        if (!_bossHidden)
                            ShowStatus(renaming ? "无法确认重命名结果，已停止后续操作。" : "无法打开 115 移动窗口，请在网盘中手动移动。");
                    }
                }
            }
        }
        finally { _processingMoves = false; }
    }

    private async Task<CloudFile?> ShowCloudPromptAsync(CloudFile video, bool rename, CancellationToken token)
    {
        while (!CanPresentMove())
            await Task.Delay(300, token);
        token.ThrowIfCancellationRequested();
        if (rename ? !_gridSettings.PromptRenameCloudVideo : !_gridSettings.PromptMoveCloudVideo)
            return video;
        using var overlay = new CloudMoveOverlay(_files, video, _site, _log, rename);
        _moveOverlay = overlay;
        var outcome = await overlay.RunAsync(_environment!, CanPresentMove, token);
        _moveOverlay = null;
        _log.Write(rename ? "cloud_rename_closed" : "cloud_move_closed", new { outcome });
        if (!_closing && !_bossHidden)
        {
            if (outcome == "unavailable")
                ShowStatus(rename ? "无法确认重命名结果，已停止后续操作。" : "未能打开 115 移动窗口，请在网盘中手动移动。");
            else if (outcome == "changed")
                ShowStatus("视频已更改或移出原目录，已停止后续操作。");
            else if (outcome == "confirmed")
                ShowStatus(rename ? "115 已确认重命名。" : "115 已接受文件操作。");
        }
        return outcome switch
        {
            "cancelled" or "kept" => video,
            "confirmed" => overlay.VerifiedFile,
            _ => null,
        };
    }

    private bool CanPresentMove() =>
        !_closing && !_bossHidden && Visible && WindowState != FormWindowState.Minimized &&
        !Application.OpenForms.Cast<Form>().Any(form => form.Modal && form.Visible);
}
