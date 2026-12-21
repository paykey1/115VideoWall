using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace VideoWall115;

internal sealed class BrowserPane : UserControl
{
    private readonly List<CoreWebView2Frame> _frames = new();
    private readonly Label _caption;
    private readonly ToolbarIconButton _mute;
    private readonly ToolTip _controlTips = new() { InitialDelay = 320, ReshowDelay = 120 };
    private readonly RunLog _log;
    private readonly Panel _top;
    internal bool IsMuted { get; private set; }
    private CancellationTokenSource? _pageFullscreen;
    private bool _immersive;
    private Point? _toolbarPointer;
    private long? _hideToolbarAt;
    private double? _sampledPosition;
    private int _playbackRevision;
    private Point? _dragOrigin;
    private VideoDragPreview? _dragPreview;

    // The 115 player keeps the webpage-wide and monitor-wide buttons separate.
    private const string EnableWebFullscreen = """
        (() => {
          const button = document.querySelector('[rel="web_fullscreen"]');
          if (!button) return false;
          const enabled = () => Boolean(button.querySelector('.iop-browser-exitfull'));
          if (!enabled()) button.click();
          return enabled();
        })()
        """;

    private const string DismissPlayerPromotion = """
        (() => {
          const close = () => {
            const box = document.getElementById('js_common_mini-dialog');
            const button = box?.querySelector('a[rel="close"]');
            if (!button || !box.getClientRects().length || getComputedStyle(box).visibility === 'hidden')
              return false;
            button.click();
            return !box.isConnected || !box.getClientRects().length;
          };
          if (close()) return;
          let checks = 0;
          const watcher = setInterval(() => {
            if (close() || ++checks >= 120) clearInterval(watcher);
          }, 500);
        })()
        """;

    internal event Action<BrowserPane>? DetachRequested;
    internal event Action<BrowserPane>? CloseRequested;
    internal event Func<string, Task>? GroupPlaybackRequested;
    internal event Func<Keys, bool>? ShortcutRequested;
    internal bool IsPlayer { get; private set; }
    internal PlayerWindow? Popout { get; set; }
    internal ToolbarIconButton MoveButton { get; }
    internal ToolbarIconButton PlaybackButton { get; }
    internal ToolbarIconButton GroupPlaybackButton { get; }
    internal ToolbarIconButton GroupMuteButton { get; }
    internal event Action? MuteChanged;
    internal bool? Playing { get; private set; }
    internal bool ToolbarVisible => _top.Visible;
    internal IntPtr ToolbarHandle => _top.Handle;
    internal WebView2 View { get; } = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Black };
    internal CoreWebView2 Core => View.CoreWebView2;
    internal int Id { get; }

    public BrowserPane(int id, RunLog log)
    {
        Id = id;
        _log = log;
        Dock = DockStyle.Fill;
        BackColor = Color.Black;
        MinimumSize = new Size(150, 100);
        _top = new Panel { Dock = DockStyle.Top, Height = 36, BackColor = Palette.Panel, Visible = false };
        _caption = new Label
        {
            Text = $"视频 {Id}", ForeColor = Palette.Text, Dock = DockStyle.Fill,
            Padding = new Padding(9, 0, 4, 0), TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true,
        };
        var controls = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight, AutoSize = true, WrapContents = false,
            Dock = DockStyle.Right, Padding = new Padding(0, 2, 4, 0),
        };
        PlaybackButton = Add(controls, ToolbarIcon.Play, "播放", async (_, _) => await CommandAsync("toggle"));
        Add(controls, ToolbarIcon.BackTen, "后退 10 秒", async (_, _) => await CommandAsync("back"));
        Add(controls, ToolbarIcon.ForwardTen, "前进 10 秒", async (_, _) => await CommandAsync("forward"));
        GroupPlaybackButton = Add(controls, ToolbarIcon.PlayAll, "全部播放", async (_, _) => await RequestGroupAsync("toggle"));
        GroupMuteButton = Add(controls, ToolbarIcon.VolumeAll, "全部静音", async (_, _) => await RequestGroupAsync("mute"));
        _mute = Add(controls, ToolbarIcon.Volume, "静音", (_, _) => ToggleMute());
        MoveButton = Add(controls, ToolbarIcon.PopOut, "移到独立窗口", (_, _) => DetachRequested?.Invoke(this));
        Add(controls, ToolbarIcon.CloseTab, "关闭视频", (_, _) => CloseRequested?.Invoke(this));
        SizeChanged += (_, _) =>
        {
            var buttonWidth = Math.Clamp((ClientSize.Width - controls.Padding.Horizontal) /
                controls.Controls.Count - 2, 15, 28);
            foreach (Control button in controls.Controls)
                button.Width = buttonWidth;
        };
        _top.Controls.Add(_caption);
        _top.Controls.Add(controls);
        Controls.Add(View);
        Controls.Add(_top);
        View.KeyDown += (_, e) =>
        {
            if (ShortcutRequested?.Invoke(e.KeyData) == true)
            {
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        };
        Disposed += (_, _) =>
        {
            FinishDrag();
            CancelPageFullscreen();
            _controlTips.Dispose();
        };
        _caption.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left)
                return;
            if (Popout is PlayerWindow window)
                window.BeginDrag();
            else if (IsPlayer)
            {
                _dragOrigin = _caption.PointToScreen(e.Location);
                Capture = true;
            }
        };
        _caption.Cursor = Cursors.SizeAll;
        _controlTips.SetToolTip(_caption, "拖动标题可交换位置、移动到另一面墙或在墙外新建视频墙");
        MouseMove += (_, e) =>
        {
            var point = PointToScreen(e.Location);
            if (_dragOrigin is not { } origin)
                return;
            if (_dragPreview is { } active)
            {
                active.Follow(point);
                return;
            }
            if (!OutsideDragThreshold(origin, point))
                return;
            var preview = new VideoDragPreview(_caption.Text, DeviceDpi);
            _dragPreview = preview;
            preview.Follow(point);
            preview.Show();
            _ = CaptureDragFrameAsync(preview);
        };
        MouseUp += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || _dragOrigin is not { } origin)
                return;
            var point = PointToScreen(e.Location);
            FinishDrag();
            Capture = false;
            if (OutsideDragThreshold(origin, point))
                WallDropRequested?.Invoke(this, point);
        };
        MouseCaptureChanged += (_, _) => { if (!Capture) FinishDrag(); };
        VisibleChanged += (_, _) => { if (!Visible && _dragOrigin.HasValue) Capture = false; };
    }

    private static bool OutsideDragThreshold(Point origin, Point location)
    {
        var size = SystemInformation.DragSize;
        var area = new Rectangle(origin.X - size.Width / 2, origin.Y - size.Height / 2, size.Width, size.Height);
        return !area.Contains(location);
    }

    private void FinishDrag()
    {
        _dragOrigin = null;
        _dragPreview?.Dispose();
        _dragPreview = null;
    }

    private async Task CaptureDragFrameAsync(VideoDragPreview preview)
    {
        if (View.CoreWebView2 is not { } core)
            return;
        try
        {
            using var image = new MemoryStream();
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, image);
            if (!preview.IsDisposed && image.Length > 0)
            {
                image.Position = 0;
                preview.SetFrame(image);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
        {
            // The preview can keep its title card when the page has no capturable frame.
        }
    }

    internal event Action<BrowserPane, Point>? WallDropRequested;
#if DEBUG
    internal Control DragTitle => _caption;
#endif

    private ToolbarIconButton Add(FlowLayoutPanel parent, ToolbarIcon icon, string label, EventHandler onClick)
    {
        var button = new ToolbarIconButton(icon, label, _controlTips);
        button.Margin = new Padding(1);
        button.Click += onClick;
        parent.Controls.Add(button);
        return button;
    }

    internal async Task InitializeAsync(CoreWebView2Environment environment)
    {
        await View.EnsureCoreWebView2Async(environment);
        if (IsDisposed)
            return;
        Core.Settings.AreDevToolsEnabled = false;
        Core.Settings.AreHostObjectsAllowed = false;
        Core.Settings.IsWebMessageEnabled = false;
        Core.FrameCreated += (_, e) =>
        {
            var frame = e.Frame;
            _frames.Add(frame);
            frame.Destroyed += (_, _) => _frames.Remove(frame);
        };
        Core.DocumentTitleChanged += (_, _) =>
        {
            if (IsPlayer && !string.IsNullOrWhiteSpace(Core.DocumentTitle))
                _caption.Text = PlayerTitle.FileName(Core.DocumentTitle);
        };
        Core.ProcessFailed += (_, e) =>
        {
            _log.Write("webview_process_failed", new { id = Id, kind = e.ProcessFailedKind.ToString() });
            _caption.Text = "播放器进程异常，请关闭后重开";
        };
        Core.IsMuted = IsMuted;
    }

    internal void MakePlayer(bool muted)
    {
        if (IsPlayer)
            return;
        IsPlayer = true;
        SetMuted(muted);
        _top.Visible = true;
        if (View.CoreWebView2 != null)
        {
            if (!string.IsNullOrWhiteSpace(Core.DocumentTitle))
                _caption.Text = PlayerTitle.FileName(Core.DocumentTitle);
        }
    }

    internal void SetWallFullscreen(bool enabled)
    {
        if (enabled == _immersive)
            return;
        _immersive = enabled;
        _toolbarPointer = null;
        _hideToolbarAt = null;
        SuspendLayout();
        try
        {
            _top.Visible = false;
            if (enabled)
            {
                _top.Dock = DockStyle.None;
                _top.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
                _top.Bounds = new Rectangle(0, 0, ClientSize.Width, _top.Height);
                _top.BringToFront();
            }
            else
            {
                _top.Dock = DockStyle.Top;
                _top.SendToBack();
                _top.Visible = IsPlayer;
            }
        }
        finally
        {
            ResumeLayout(true);
        }
    }

    internal void UpdateWallHover(Point? position, long now)
    {
        if (!_immersive)
            return;
        if (position != _toolbarPointer)
        {
            _toolbarPointer = position;
            if (position.HasValue || _hideToolbarAt.HasValue)
                _hideToolbarAt = now + 1000;
        }
        if (_hideToolbarAt <= now)
            _hideToolbarAt = null;
        var visible = _dragOrigin.HasValue || _hideToolbarAt.HasValue;
        if (_top.Visible == visible)
            return;
        _top.Visible = visible;
        if (visible)
            _top.BringToFront();
    }

    internal void CancelPageFullscreen()
    {
        _pageFullscreen?.Cancel();
        _pageFullscreen = null;
    }

    internal async Task ApplyPageFullscreenAsync()
    {
        CancelPageFullscreen();
        using var request = new CancellationTokenSource();
        _pageFullscreen = request;
        try
        {
            await Core.ExecuteScriptAsync(DismissPlayerPromotion);
            for (var attempt = 0; attempt < 80 && !request.IsCancellationRequested && !IsDisposed; attempt++)
            {
                if (await Core.ExecuteScriptAsync(EnableWebFullscreen) == "true")
                {
                    if (!request.IsCancellationRequested)
                        _log.Write("page_fullscreen_enabled", new { Id });
                    return;
                }
                await Task.Delay(250, request.Token);
            }
            if (!request.IsCancellationRequested && !IsDisposed)
                _log.Write("page_fullscreen_unavailable", new { Id });
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            if (!request.IsCancellationRequested && !IsDisposed)
                _log.Write("page_fullscreen_failed", new { Id, errorType = ex.GetType().Name });
        }
        finally
        {
            if (_pageFullscreen == request)
                _pageFullscreen = null;
        }
    }

    private void ToggleMute()
    {
        if (View.CoreWebView2 != null)
            SetMuted(!IsMuted);
    }

    internal void SetMuted(bool value)
    {
        var changed = IsMuted != value;
        IsMuted = value;
        _mute.SetIcon(value ? ToolbarIcon.Muted : ToolbarIcon.Volume, value ? "取消静音" : "静音");
        if (View.CoreWebView2 is { } core)
        {
            try
            {
                core.IsMuted = value;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                _log.Write("player_mute_failed", new { Id, muted = value, errorType = ex.GetType().Name });
            }
        }
        if (changed)
            MuteChanged?.Invoke();
    }

    internal async Task SilenceAsync()
    {
        if (IsDisposed)
            return;
        try
        {
            SetMuted(true);
            if (View.CoreWebView2 != null)
                await RunInPageAsync("(() => { for (const media of document.querySelectorAll('video, audio')) media.pause(); return false; })()");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            // The page may be closing concurrently.
        }
    }

    internal async Task<bool> CommandAsync(string command)
    {
        if (View.CoreWebView2 == null || IsDisposed)
            return false;
        var action = command switch
        {
            "play" => "v.play().catch(() => {}); return true;",
            "pause" => "v.pause(); return true;",
            "toggle" => "if (v.paused || v.ended) v.play().catch(() => {}); else v.pause(); return true;",
            "back" => "v.currentTime = Math.max(0, v.currentTime - 10); return true;",
            "forward" => "v.currentTime = Number.isFinite(v.duration) ? Math.min(v.duration, v.currentTime + 10) : v.currentTime + 10; return true;",
            _ => throw new ArgumentOutOfRangeException(nameof(command)),
        };
        var script = VideoScript(action);
        try
        {
            return await RunInPageAsync(script);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            _log.Write("player_control_failed", new { id = Id, command, errorType = ex.GetType().Name });
            return false;
        }
    }

    internal async Task SyncPlaybackAsync()
    {
        if (IsDisposed || View.CoreWebView2 == null)
            return;
        try
        {
            var revision = _playbackRevision;
            var result = await FindPageResultAsync(VideoScript("return { playing: !v.paused && !v.ended, seconds: v.currentTime };"),
                value => value.StartsWith('{'));
            if (IsDisposed || revision != _playbackRevision)
                return;
            Playing = null;
            if (result != null)
            {
                using var sample = System.Text.Json.JsonDocument.Parse(result);
                var media = sample.RootElement;
                Playing = media.GetProperty("playing").GetBoolean();
                if (media.GetProperty("seconds").ValueKind == System.Text.Json.JsonValueKind.Number &&
                    media.GetProperty("seconds").TryGetDouble(out var seconds) && double.IsFinite(seconds) && seconds >= 0)
                    _sampledPosition = seconds;
            }
            PlaybackButton.SetIcon(Playing == true ? ToolbarIcon.Pause : ToolbarIcon.Play,
                Playing == true ? "暂停" : "播放");
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            Playing = null;
        }
    }

    internal double? PendingResumePosition { get; set; }
    internal double? PlaybackPosition => PendingResumePosition ?? _sampledPosition;

    internal void ResetPlaybackSample()
    {
        _playbackRevision++;
        _sampledPosition = null;
    }

    internal async Task<bool> ResumeAtAsync(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 1 || IsDisposed || View.CoreWebView2 == null)
            return false;
        var revision = _playbackRevision;
        var source = Core.Source;
        var position = System.Text.Json.JsonSerializer.Serialize(seconds);
        var script = VideoScript($$"""
            if (v.readyState < 1 || !Number.isFinite(v.duration) || v.duration <= 0 || !v.seekable.length)
                return null;
            const target = Math.min({{position}}, Math.max(0, v.duration - 0.25));
            if (v.seeking) return 0;
            if (Math.abs(v.currentTime - target) <= 0.75) return 1;
            v.currentTime = target;
            return 0;
            """);
        try
        {
            for (var attempt = 0; attempt < 80 && !IsDisposed && revision == _playbackRevision && Core.Source == source; attempt++)
            {
                if (await FindPageResultAsync(script, value => value is "0" or "1") == "1")
                {
                    await SyncPlaybackAsync();
                    return true;
                }
                await Task.Delay(250);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
        }
        return false;
    }

    internal void SetGroupControls(bool anyPlaying, bool allMuted)
    {
        GroupPlaybackButton.SetIcon(anyPlaying ? ToolbarIcon.PauseAll : ToolbarIcon.PlayAll, anyPlaying ? "全部暂停" : "全部播放");
        GroupMuteButton.SetIcon(allMuted ? ToolbarIcon.MutedAll : ToolbarIcon.VolumeAll, allMuted ? "全部打开声音" : "全部静音");
    }

    private Task RequestGroupAsync(string command) =>
        GroupPlaybackRequested?.Invoke(command) ?? Task.CompletedTask;

    private static string VideoScript(string action) => @"(() => {
        const videos = Array.from(document.querySelectorAll('video')).filter(v => v.currentSrc);
        const v = videos.find(item => !item.paused && item.getClientRects().length) ||
                  videos.find(item => item.getClientRects().length) || videos[0];
        if (!v) return null;
        try { " + action + @" } catch (_) { return null; }
      })()";

    internal async Task<bool> RunInPageAsync(string script) =>
        await FindPageResultAsync(script, value => value == "true") != null;

    internal async Task<string?> FindPageResultAsync(string script, Func<string, bool> accepted)
    {
        var result = await Core.ExecuteScriptAsync(script);
        if (accepted(result))
            return result;
        foreach (var frame in _frames.ToArray())
        {
            try
            {
                if (frame.IsDestroyed() != 0)
                    continue;
                result = await frame.ExecuteScriptAsync(script);
                if (accepted(result))
                    return result;
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
            {
                // The frame navigated or closed while running the command.
            }
        }
        return null;
    }
}
