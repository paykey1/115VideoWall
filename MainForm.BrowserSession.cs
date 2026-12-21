namespace VideoWall115;

internal sealed record BrowserTabSession(string[] Addresses);

internal sealed partial class MainForm
{
    private readonly LocalJsonFile<BrowserTabSession> _browserSessionFile;
    private readonly string[] _previousBrowserTabs;
    private bool _restoringBrowserTabs;

    private string? RememberableBrowserAddress(string? address)
    {
        if (address == "about:blank")
            return address;
        return BrowserDataStore.CanRemember(address) &&
               !_site.IsPlayer(address!) &&
               SitePolicy.TryWebAddress(address!, out var uri)
            ? uri.AbsoluteUri : null;
    }

    private IEnumerable<string> CurrentBrowserAddresses()
    {
        // Only the visible tab strip owns saved tabs. Players and workers live outside it.
        foreach (var tab in _files.Pages)
        {
            if (tab.Tag is not BrowserPane { IsDisposed: false, IsPlayer: false } pane || pane == _primary)
                continue;
            var address = pane.View.CoreWebView2?.Source;
            if (address is null or "about:blank")
                address = tab.PendingAddress ?? address;
            if (RememberableBrowserAddress(address) is { } saved)
                yield return saved;
        }
    }

    private void SaveBrowserTabs()
    {
        if (_primary?.View.CoreWebView2 != null)
            _browserSessionFile.TryWrite(new BrowserTabSession(CurrentBrowserAddresses().Take(BrowserCapacity - 1).ToArray()));
    }

    private async Task RestoreBrowserTabsAsync()
    {
        if (_closing || _restoringBrowserTabs || _previousBrowserTabs.Length == 0 ||
            _primary?.View.CoreWebView2 == null)
            return;
        _restoringBrowserTabs = true;
        UpdateFileButtons();
        try
        {
            var open = CurrentBrowserAddresses().GroupBy(address => address)
                .ToDictionary(group => group.Key, group => group.Count());
            var reopened = 0;
            var remaining = 0;
            foreach (var address in _previousBrowserTabs)
            {
                if (_closing)
                    return;
                if (open.TryGetValue(address, out var count) && count > 0)
                {
                    open[address] = count - 1;
                    continue;
                }
                if (_tabs.Count >= BrowserCapacity || await OpenTabAsync(address, select: false) == null)
                    remaining++;
                else
                    reopened++;
            }
            ShowStatus(remaining > 0 ? $"已恢复 {reopened} 个标签，另有 {remaining} 个未打开。"
                : reopened > 0 ? $"已恢复 {reopened} 个标签。" : "上次的标签已全部打开。");
            _log.Write("browser_tabs_restored", new { reopened, remaining });
        }
        finally
        {
            _restoringBrowserTabs = false;
            if (!_closing)
                UpdateFileButtons();
        }
    }
}
