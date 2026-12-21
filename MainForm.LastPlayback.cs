using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace VideoWall115;

internal sealed record LastPlaybackWall(string DisplayName, bool Portrait, WindowPlacement Placement, string[] Addresses);

internal sealed record LastPlayback(string[] Addresses, Dictionary<string, double>? Positions = null,
    LastPlaybackWall[]? Walls = null);

internal sealed partial class MainForm
{
    private readonly LocalJsonFile<LastPlayback> _lastPlaybackFile;
    private string[] _lastPlayback;
    private LastPlaybackWall[] _lastPlaybackWalls = [];
    private Dictionary<string, double> _lastPlaybackPositions = new();
    private bool _restoringPlayback;

    private string? PlayerAddress(BrowserPane pane) =>
        _site.ResumePlayerAddress(pane.View.CoreWebView2?.Source);

    private void SaveLastPlayback()
    {
        var addresses = new HashSet<string>();
        var positions = new Dictionary<string, double>();
        var groups = new List<LastPlaybackWall>();
        foreach (var wall in _walls.OrderBy(wall => wall.Number))
            SaveGroup(wall, wall.Players);
        foreach (var pane in _players.Where(pane => pane.Popout != null))
            SaveGroup(pane.Popout!, [pane]);
        var list = groups.SelectMany(group => group.Addresses).ToArray();
        if (list.Length == 0 || !_lastPlaybackFile.TryWrite(new LastPlayback(list, positions, groups.ToArray())))
            return;
        _lastPlayback = list;
        _lastPlaybackWalls = groups.ToArray();
        _lastPlaybackPositions = positions;
        RefreshRestoreButtons();

        void SaveGroup(BorderlessWindow window, IEnumerable<BrowserPane> panes)
        {
            var group = new List<string>();
            foreach (var pane in panes)
            {
                if (PlayerAddress(pane) is not { } address || !addresses.Add(address))
                    continue;
                group.Add(address);
                if (pane.PlaybackPosition is { } seconds)
                    positions[address] = seconds;
                else if (_lastPlaybackPositions.TryGetValue(address, out var saved))
                    positions[address] = saved;
            }
            if (group.Count == 0)
                return;
            var placement = window.CapturePlacement();
            var screen = Screen.FromRectangle(placement.Rectangle);
            groups.Add(new LastPlaybackWall(screen.DeviceName, IsPortrait(screen), placement, group.ToArray()));
        }
    }

    private void AttachPlaybackResume(BrowserPane pane, string address, double seconds)
    {
        var core = pane.Core;
        ulong? requestedNavigation = null;
        pane.PendingResumePosition = seconds;
        core.NavigationStarting += RecordNavigation;
        core.NavigationCompleted += Resume;

        void RecordNavigation(object? sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (!e.Cancel && _site.ResumePlayerAddress(e.Uri) == address)
                requestedNavigation ??= e.NavigationId;
        }

        async void Resume(object? sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            if (e.NavigationId != requestedNavigation)
                return;
            core.NavigationStarting -= RecordNavigation;
            core.NavigationCompleted -= Resume;
            try
            {
                if (!_closing && e.IsSuccess && PlayerAddress(pane) == address)
                    _log.Write("last_playback_seek", new { pane.Id, applied = await pane.ResumeAtAsync(seconds) });
            }
            finally
            {
                pane.PendingResumePosition = null;
            }
        }
    }

    private void RefreshRestoreButtons()
    {
        foreach (var wall in _walls)
            wall.SetRestoreAvailable(_lastPlayback.Length > 0 && !_restoringPlayback);
    }

    internal async Task<int> RestoreLastPlaybackAsync()
    {
        if (_closing || _restoringPlayback || _lastPlayback.Length == 0 || _environment == null)
            return 0;
        _restoringPlayback = true;
        RefreshRestoreButtons();
        try
        {
            if (!await Has115SessionAsync())
            {
                ShowStatus("请先在 115 文件标签登录，再点击“打开上次在播”。");
                if (Visible && !_bossHidden && _primary is { } primary && _tabs.TryGetValue(primary, out var tab))
                {
                    _files.SelectedTab = tab;
                    if (WindowState == FormWindowState.Minimized)
                        WindowState = LastVisibleState;
                    Activate();
                }
                return 0;
            }

            var open = _players.Select(PlayerAddress).OfType<string>().ToHashSet();
            var pending = _lastPlayback.Where(address => !open.Contains(address)).ToArray();
            if (pending.Length == 0)
            {
                ShowStatus("上次保存的视频已全部打开。");
                return 0;
            }

            var opened = 0;
            var unassigned = pending.ToHashSet();
            var displays = OrderedWallDisplays();
            if (_lastPlaybackWalls.Length > 0)
                _restoreWallFullscreen = false;
            foreach (var group in _lastPlaybackWalls)
            {
                var groupAddresses = (group.Addresses ?? []).Select(_site.ResumePlayerAddress).OfType<string>()
                    .Where(unassigned.Remove).ToArray();
                if (groupAddresses.Length == 0)
                    continue;
                var display = ResolvePlaybackDisplay(group, displays, item => item.DeviceName, IsPortrait);
                var sameDisplay = display.DeviceName == group.DisplayName && IsPortrait(display) == group.Portrait;
                var first = true;
                foreach (var batch in groupAddresses.Chunk(_gridSettings.CapacityOn(IsPortrait(display))))
                {
                    if (_closing || _players.Count >= TotalCapacity)
                        break;
                    var placement = first && sameDisplay ? group.Placement : null;
                    var target = OpenWallOn(display, placement);
                    foreach (var address in batch.Take(TotalCapacity - _players.Count))
                    {
                        if (!_closing && target.IsDisposed)
                            target = OpenWallOn(display, placement);
                        await TryOpen(address, target);
                    }
                    if (target is { IsDisposed: false } && target.Players.Count > 0 && placement?.Fullscreen == true)
                        target.SetFullscreen(true);
                    first = false;
                }
            }
            foreach (var address in pending.Where(unassigned.Contains))
            {
                if (_closing || _players.Count >= TotalCapacity)
                    break;
                await TryOpen(address, null);
            }

            async Task TryOpen(string address, WallWindow? target)
            {
                if (_closing || target is { IsDisposed: true })
                    return;
                var seconds = _lastPlaybackPositions.TryGetValue(address, out var position) ? position : (double?)null;
                if (await OpenDirectAsync(address, seconds, target))
                    opened++;
            }
            if (!_closing)
            {
                var remaining = pending.Length - opened;
                ShowStatus(remaining > 0
                    ? $"已打开 {opened} 个上次的播放页面，另有 {remaining} 个未打开。"
                    : $"已打开 {opened} 个上次的播放页面。");
                _log.Write("last_playback_opened", new { opened, remaining });
            }
            return opened;
        }
        finally
        {
            _restoringPlayback = false;
            if (!_closing)
                RefreshRestoreButtons();
        }
    }

    internal static T ResolvePlaybackDisplay<T>(LastPlaybackWall group, T[] displays,
        Func<T, string> name, Func<T, bool> portrait)
    {
        foreach (var display in displays)
            if (name(display) == group.DisplayName && portrait(display) == group.Portrait)
                return display;
        foreach (var display in displays)
            if (portrait(display) == group.Portrait)
                return display;
        return displays[0];
    }

    private async Task<bool> Has115SessionAsync()
    {
        if (_primary is not { IsDisposed: false } pane || pane.View.CoreWebView2 == null ||
            !_site.IsOfficialSignInPage(pane.Core.Source))
            return false;
        var check = $$"""
            (() => {
              if (!{{JsonSerializer.Serialize(_site.SignInOrigins)}}.includes(location.origin)) return false;
              const id = window.USER_ID || window.USER_INFO?.USER_ID || window.COMMONHEADERUSERINFO?.user_id;
              return /^[1-9]\d*$/.test(String(id));
            })()
            """;
        try
        {
            return await pane.RunInPageAsync(check);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }
}
