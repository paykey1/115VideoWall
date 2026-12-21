using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace VideoWall115;

// A dedicated 115 document keeps each file prompt independent of the selected site and the download worker.
internal sealed class CloudMoveOverlay : Panel
{
    private readonly BrowserTabs _tabs;
    private readonly CloudFile _video;
    private readonly SitePolicy _site;
    private readonly RunLog _log;
    private readonly Label _caption;
    private readonly bool _rename;
    private bool _advanced;
    private bool _presented;
    private bool _dismissed;
    internal CloudFile VerifiedFile { get; private set; }
    internal WebView2 View { get; } = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.White };

    internal CloudMoveOverlay(BrowserTabs tabs, CloudFile video, SitePolicy site, RunLog log, bool rename)
    {
        _tabs = tabs;
        VerifiedFile = _video = video;
        _rename = rename;
        _site = site;
        _log = log;
        BackColor = Palette.Panel;
        Padding = new Padding(1);
        _caption = new Label
        {
            Text = (rename ? "重命名视频   " : "移动视频   ") + video.Name, ForeColor = Palette.Text, Dock = DockStyle.Top,
            Padding = new Padding(12, 0, 12, 0), TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true, UseMnemonic = false,
        };
        Controls.Add(View);
        Controls.Add(_caption);
        Left = -2000;
        tabs.Controls.Add(this);
        tabs.SizeChanged += LayoutPicker;
        DpiChangedAfterParent += LayoutPicker;
        LayoutPicker(null, EventArgs.Empty);
    }

    private void LayoutPicker(object? sender, EventArgs e)
    {
        var bounds = _tabs.PageBounds;
        var dpi = DeviceDpi / 96d;
        var (contentWidth, contentHeight) = _advanced ? (1022, 720) : _rename ? (522, 344) : (722, 586);
        var width = Math.Max(1, Math.Min(bounds.Width - 12, (int)((contentWidth + 2) * dpi)));
        var height = Math.Max(1, Math.Min(bounds.Height - 12, (int)((contentHeight + 34) * dpi)));
        _caption.Height = (int)(32 * dpi);
        Bounds = new Rectangle(_presented ? bounds.X + (bounds.Width - width) / 2 : -width - 2,
            bounds.Y + (bounds.Height - height) / 2, width, height);
        if (View.CoreWebView2 != null)
            View.ZoomFactor = Math.Clamp(Math.Min((width - 2d) / contentWidth,
                (height - _caption.Height - 2d) / contentHeight) / dpi, .25, 1);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _tabs.SizeChanged -= LayoutPicker;
        base.Dispose(disposing);
    }

    internal async Task<string> RunAsync(CoreWebView2Environment environment, Func<bool> canPresent,
        CancellationToken token)
    {
        await View.EnsureCoreWebView2Async(environment);
        token.ThrowIfCancellationRequested();
        var core = View.CoreWebView2;
        core.IsMuted = true;
        core.Settings.AreHostObjectsAllowed = false;
        core.Settings.IsWebMessageEnabled = false;
        core.Settings.AreDefaultContextMenusEnabled = false;
        core.Settings.AreDevToolsEnabled = false;
        core.NewWindowRequested += (_, e) => e.Handled = true;
        core.DownloadStarting += (_, e) => e.Cancel = true;
        core.LaunchingExternalUriScheme += (_, e) => e.Cancel = true;
        core.NavigationStarting += (_, e) => e.Cancel = !_site.IsCloudDownloadPage(e.Uri);
        View.KeyDown += (_, e) =>
        {
            if (e.KeyData == Keys.Escape || e.KeyData == (Keys.Control | Keys.W))
            {
                e.Handled = true;
                _dismissed = true;
            }
        };
        LayoutPicker(null, EventArgs.Empty);
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        core.NavigationCompleted += (_, e) => loaded.TrySetResult(e.IsSuccess);
        core.Navigate(new Uri(_site.Home, $"/?cid={_video.ParentId}&offset=0&mode=wangpan").AbsoluteUri);
        if (!await loaded.Task.WaitAsync(TimeSpan.FromSeconds(15), token))
            return "unavailable";

        // The item may have been moved already while this request waited behind another picker.
        var client = new CloudCleanupClient(core, _site, _log);
        var rows = await client.ListAsync(_video.ParentId, _rename ? "rename_verify" : "move_verify", token, onlyId: _video.Id);
        if (rows == null)
            return "unavailable";
        if (rows is not [var original] || !SameVideo(original) || original.Name != _video.Name)
            return "changed";

        var script = PickerScript();
        var until = Environment.TickCount64 + 15000;
        long verifyUntil = 0;
        var checks = 0;
        while (!IsDisposed)
        {
            token.ThrowIfCancellationRequested();
            var state = await core.ExecuteScriptAsync(script).WaitAsync(TimeSpan.FromSeconds(5), token);
            if (_rename && state == "\"kept\"")
                return "kept";
            if (_rename && state is "\"submitted\"" or "\"acknowledged\"" or "\"unchanged\"")
            {
                // The native dialog can close before the callback, or never report the new name.
                // Use the directory's actual name for the same ID, never a filename search.
                if (verifyUntil == 0)
                {
                    verifyUntil = Environment.TickCount64 + 15000;
                    _presented = false;
                    LayoutPicker(null, EventArgs.Empty);
                }
                checks++;
                var current = await client.ListAsync(_video.ParentId, "rename_result", token, onlyId: _video.Id);
                if (current is [var file])
                {
                    if (!SameVideo(file))
                        return "changed";
                    if (file.Name != _video.Name || state == "\"unchanged\"")
                    {
                        VerifiedFile = file;
                        _log.Write("cloud_rename_verified", new { checks, callback = state != "\"submitted\"" });
                        return "confirmed";
                    }
                }
                if (Environment.TickCount64 >= verifyUntil)
                {
                    _log.Write("cloud_rename_unverified", new { checks, callback = state != "\"submitted\"",
                        reason = current == null ? "listing_unavailable" : current.Length == 0 ? "missing" : "old_name" });
                    return "unavailable";
                }
                await Task.Delay(Math.Min(1000, checks * 250), token);
                continue;
            }
            if (state == "\"confirmed\"")
                return "confirmed";
            if (state == "\"closed\"" || _dismissed && state != "\"sending\"")
                return "cancelled";
            if (state is "\"open\"" or "\"advanced\"")
            {
                if (!_advanced && state == "\"advanced\"")
                {
                    _advanced = true;
                    LayoutPicker(null, EventArgs.Empty);
                }
                if (!_presented && canPresent())
                {
                    _presented = true;
                    LayoutPicker(null, EventArgs.Empty);
                    BringToFront();
                    _log.Write(_rename ? "cloud_rename_presented" : "cloud_move_presented");
                }
            }
            else if (state != "\"sending\"" && (_presented || Environment.TickCount64 >= until))
                return "unavailable";
            await Task.Delay(200, token);
        }
        return "cancelled";
    }

    private bool SameVideo(CloudFile file) =>
        file.Id == _video.Id && file.ParentId == _video.ParentId && file.Size == _video.Size &&
        CloudCleanupClient.IsVideo(file);

    private string PickerScript() => $$"""
        (() => {
          if (!{{JsonSerializer.Serialize(_site.CloudOrigins)}}.includes(location.origin)) return 'wait';
          const visible = el => !!el?.isConnected && !!el.getClientRects().length &&
              getComputedStyle(el).visibility !== 'hidden';
          const rename = {{JsonSerializer.Serialize(_rename)}};
          let job = document.videoWallFilePrompt;
          if (!job) {
            const api = rename ? window.Core?.FileReNameDG : window.Core?.TreeDG;
            if (typeof api?.Show !== 'function' || (!rename && typeof window.$ !== 'function')) return 'wait';
            const id = {{JsonSerializer.Serialize(_video.Id)}};
            job = document.videoWallFilePrompt = {};
            if (rename) {
              const name = {{JsonSerializer.Serialize(_video.Name)}};
              const single = [{file_id:id, file_name:name, file_new_name:name, file_type:'1',
                  file_category:'1', ico:name.split('.').pop(), iv:1}];
              api.Show(id, name, reply => {
                if (!reply) { if (!job.sent) job.cancelled = true; return; }
                job.result = reply.data?.[id] === name ? 'unchanged' : 'acknowledged';
              }, null, single);
            } else {
              const row = document.createElement('li');
              row.setAttribute('file_type', '1');
              row.setAttribute('file_id', id);
              api.Show({list: [window.$(row)], win: window, has_dir: false, type: 'move',
                        callback: () => { job.done = true; } });
            }
          }
          if (job.cancelled) return 'closed';
          if (job.kept) return 'kept';
          if (job.result) return job.result;
          if (job.done) return 'confirmed';
          if (job.advanced) return 'advanced';
          if (!job.box) {
            const box = [...document.querySelectorAll('.dialog-box')].find(el => visible(el) && (rename
                ? el.querySelector('.file-rename input[rel="file_name"]')
                : el.querySelector('[btn="confirm"]')?.textContent.trim() === '移动到这里'));
            if (!box) return 'wait';
            job.box = box;
            box.classList.add(rename ? 'wall-rename-picker' : 'wall-move-picker');
            const style = document.createElement('style');
            style.textContent = `
                html,body { overflow:hidden !important; background:#1b232e !important; }
                body > :not(.dialog-box,.dialog-back-mask,.popup-hint,.ex-popoup-hint,.btn-hint-wrap,:has(.dialog-box)) {
                    visibility:hidden !important; pointer-events:none !important;
                }
                .wall-move-picker,.wall-rename-picker { position:fixed !important; top:50% !important; left:50% !important;
                    margin:0 !important; transform:translate(-50%,-50%) !important; }
            `;
            document.head.append(style);
            const input = rename && box.querySelector('.file-rename input[rel="file_name"]');
            const original = input?.value;
            function confirm(event) {
              // An unchanged name needs no write. The move picker rechecks the original file.
              if (rename && original && input.isConnected && input.value.trim() === original.trim()) {
                event.preventDefault();
                event.stopImmediatePropagation();
                job.kept = true;
                return;
              }
              job.sent = performance.now();
            }
            box.addEventListener('click', event => {
              if (event.target.closest('[btn="confirm"]')) confirm(event);
              if (event.target.closest('[btn="cancel"],[btn="close"]')) job.cancelled = true;
              if (rename && event.target.closest('[btn="advance"]')) job.advanced = true;
            }, true);
            box.addEventListener('keydown', event => {
              if (rename && event.target === input && event.key === 'Enter' && !event.isComposing) confirm(event);
            }, true);
          }
          if (visible(job.box)) return 'open';
          if (rename && job.sent) return 'submitted';
          if (job.sent) return performance.now() - job.sent < 15000 ? 'sending' : 'unknown';
          return 'closed';
        })()
        """;
}
