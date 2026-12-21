namespace VideoWall115;

internal sealed partial class MainForm
{
    internal static bool IsPortrait(Screen screen) => screen.Bounds.Height > screen.Bounds.Width;

    private Screen[] OrderedWallDisplays() => OrderWallDisplays(Screen.AllScreens, _gridSettings.DisplayOrder,
        screen => screen.DeviceName, screen => screen.Primary);

    internal static T[] OrderWallDisplays<T>(T[] displays, string[]? priority, Func<T, string> name, Func<T, bool> primary)
    {
        var order = priority ?? [];
        return displays.OrderBy(display =>
        {
            var index = Array.IndexOf(order, name(display));
            return index < 0 ? int.MaxValue : index;
        }).ThenByDescending(primary).ToArray();
    }

    private WallWindow CreateWall(Point? drop = null, Screen? display = null, WindowPlacement? placement = null)
    {
        var grid = new TableLayoutPanel { Dock = DockStyle.Fill, BackColor = Color.Black };
        var wall = new WallWindow(grid, AllAsync, ++_nextWallNumber);
#if DEBUG
        if (HideTestWalls)
            wall.Opacity = 0;
#endif
        wall.FullscreenChanged += () => UpdateWallChrome(wall);
        wall.PointerUpdated += (point, now) => UpdateWallPointer(wall, point, now);
        wall.RestoreRequested += RestoreLastPlaybackAsync;
        wall.SetRestoreAvailable(_lastPlayback.Length != 0 && !_restoringPlayback);
        wall.TitleDropped += point =>
        {
            if (wall.Players.Count == 1 && FindDropWall(wall, point) is { } target)
            {
                var pane = wall.Players[0];
                BeginInvoke((MethodInvoker)(() => MoveVideoToWall(pane, target, point, swapOccupied: false)));
            }
        };
        wall.DisplayCheckRequested += () => AdaptWallToDisplay(wall);
        wall.Activated += (_, _) => PreferWall(wall);
        wall.ClosePlayersRequested += () => BeginInvoke((MethodInvoker)(() =>
        {
            if (wall.Players.Count > 0 && wall.Players.Count == _players.Count)
                SaveLastPlayback();
            foreach (var pane in wall.Players.ToArray())
                RemovePane(pane);
            if (wall == _wallWindow && !wall.IsDisposed)
                wall.Hide();
        }));
        wall.SetHasPlayers(false);
        _walls.Add(wall);
        UpdateGroupControls();
        if (display != null || drop.HasValue)
            PlaceWall(wall, display ?? Screen.FromPoint(drop!.Value), drop, placement);
        return wall;
    }

    private void PlaceWall(WallWindow wall, Screen display, Point? drop = null, WindowPlacement? placement = null)
    {
        wall.DisplayName = display.DeviceName;
        wall.PortraitLayout = IsPortrait(display);
        wall.DisplayArea = display.WorkingArea;
        if (wall == _wallWindow)
            _wallPlaced = true;

        wall.StartPosition = FormStartPosition.Manual;
        wall.WindowState = FormWindowState.Normal;
        var area = display.WorkingArea;
        if (placement is { IsValid: true })
        {
            wall.PlaceAt(FitWallBounds(placement.Rectangle, area), placement.Maximized);
            return;
        }
        var siblings = _walls.Count(other => other != wall && other.DisplayName == display.DeviceName);
        var width = Math.Min(area.Width, wall.PortraitLayout ? area.Width * 9 / 10 : Math.Min(1450, area.Width * 4 / 5));
        var height = Math.Min(area.Height, wall.PortraitLayout ? area.Height * 9 / 10 : Math.Min(900, area.Height * 4 / 5));
        var offset = 24 + siblings * 36;
        var left = drop is { } point ? point.X - width / 2 : area.Left + offset;
        var top = drop is { } cursor ? cursor.Y - 24 : area.Top + offset;
        wall.PlaceAt(FitWallBounds(new Rectangle(left, top, width, height), area));
    }

    internal static Rectangle FitWallBounds(Rectangle bounds, Rectangle area)
    {
        var width = Math.Min(bounds.Width, area.Width);
        var height = Math.Min(bounds.Height, area.Height);
        return new Rectangle(Math.Clamp(bounds.Left, area.Left, area.Right - width),
            Math.Clamp(bounds.Top, area.Top, area.Bottom - height), width, height);
    }

    private void AdaptWallToDisplay(WallWindow wall)
    {
        if (_closing || !wall.Visible || wall.IsDisposed || wall.Fullscreen ||
            wall.WindowState == FormWindowState.Minimized)
            return;
        var display = Screen.FromRectangle(wall.Bounds);
        var portrait = IsPortrait(display);
        if (wall.DisplayName == display.DeviceName && wall.PortraitLayout == portrait && wall.DisplayArea == display.WorkingArea)
            return;
        var orientationChanged = wall.PortraitLayout != portrait;
        wall.DisplayName = display.DeviceName;
        wall.PortraitLayout = portrait;
        wall.DisplayArea = display.WorkingArea;
        if (wall.WindowState == FormWindowState.Normal)
        {
            if (orientationChanged)
                PlaceWall(wall, display, new Point(wall.Left + wall.Width / 2, wall.Top + 24));
            else
                wall.Bounds = FitWallBounds(wall.Bounds, display.WorkingArea);
        }
        ReflowWall(wall, display);
    }

    private void ReflowWall(WallWindow wall, Screen display)
    {
        var capacity = CapacityFor(wall);
        var overflow = wall.Players.Skip(capacity).ToArray();
        foreach (var pane in overflow)
        {
            wall.Players.Remove(pane);
            wall.Grid.Controls.Remove(pane);
        }
        LayoutWall(wall);
        foreach (var group in overflow.Chunk(capacity))
        {
            var next = CreateWall(display: display);
            next.Players.AddRange(group);
            LayoutWall(next);
            ShowWall(next, activate: false);
        }
    }

    private void PreferWall(WallWindow wall)
    {
        if (!_walls.Remove(wall))
            return;
        _walls.Add(wall);
        _preferredWall = wall;
    }

    private WallWindow PickWall()
    {
        var displays = OrderedWallDisplays();
        foreach (var display in displays)
        {
            var walls = _walls.Where(wall => wall.DisplayName == display.DeviceName).ToArray();
            var available = walls.LastOrDefault(wall => wall.Players.Count < CapacityFor(wall));
            if (available != null)
                return available;
            if (walls.Length == 0)
                return OpenWallOn(display);
        }
        return OpenWallOn(displays[0]);
    }

    private WallWindow OpenWallOn(Screen display, WindowPlacement? placement = null)
    {
        if (_wallWindow.Players.Count != 0 || _wallWindow.Visible && _wallWindow.DisplayName != display.DeviceName)
            return CreateWall(display: display, placement: placement);
        if (!_wallPlaced || _wallWindow.DisplayName != display.DeviceName || placement != null)
        {
            if (!_wallPlaced)
            {
                var saved = _windowLayouts.Get("wall");
                if (placement == null && saved != null &&
                    Screen.FromRectangle(saved.Rectangle).DeviceName == display.DeviceName)
                    placement = saved;
            }
            PlaceWall(_wallWindow, display, placement: placement);
        }
        return _wallWindow;
    }

    private WallWindow? WallFor(BrowserPane pane) => _walls.FirstOrDefault(wall => wall.Players.Contains(pane));

    private bool UsesFixedGrid(WallWindow wall) => wall.PortraitLayout || !_gridSettings.Automatic;

    private static TableLayoutPanelCellPosition? CellAt(WallWindow wall, Point point)
    {
        var grid = wall.Grid;
        var local = grid.PointToClient(point);
        if (!grid.ClientRectangle.Contains(local))
            return null;
        var column = TrackAt(local.X, grid.GetColumnWidths());
        var row = TrackAt(local.Y, grid.GetRowHeights());
        return column >= 0 && row >= 0 ? new TableLayoutPanelCellPosition(column, row) : null;

        static int TrackAt(int coordinate, int[] sizes)
        {
            for (var index = 0; index < sizes.Length; index++)
            {
                if (coordinate < sizes[index])
                    return index;
                coordinate -= sizes[index];
            }
            return -1;
        }
    }

#if DEBUG
    internal BrowserPane AddTestPlayer() => AddPane(player: true);
    internal bool HideTestWalls { get; set; }
    internal WallWindow[] TestWalls => _walls.OrderBy(wall => wall.Number).ToArray();
#endif

    private WallWindow? FindDropWall(WallWindow source, Point point) =>
        _walls.LastOrDefault(wall => wall != source && wall.IsAt(point)) ??
        _walls.LastOrDefault(wall => wall != source && wall.ContainsDropPoint(point));

    private void DropVideo(BrowserPane pane, Point point)
    {
        if (_closing || WallFor(pane) is not { } source)
            return;
        if (_walls.LastOrDefault(wall => wall != source && wall.IsAt(point)) is { } visibleTarget)
        {
            MoveVideoToWall(pane, visibleTarget, point);
            return;
        }

        if (UsesFixedGrid(source) && CellAt(source, point) is { } cell)
        {
            var grid = source.Grid;
            var current = grid.GetCellPosition(pane);
            if (cell == current)
                return;
            grid.SuspendLayout();
            try
            {
                if (grid.GetControlFromPosition(cell.Column, cell.Row) is BrowserPane occupant)
                    grid.SetCellPosition(occupant, current);
                grid.SetCellPosition(pane, cell);
                LayoutWall(source);
            }
            finally
            {
                grid.ResumeLayout(true);
            }
            PreferWall(source);
            return;
        }

        var destination = source.Players.FindIndex(video => video != pane &&
            video.RectangleToScreen(video.ClientRectangle).Contains(point));
        if (destination >= 0)
        {
            var from = source.Players.IndexOf(pane);
            (source.Players[from], source.Players[destination]) = (source.Players[destination], pane);
            LayoutWall(source);
            PreferWall(source);
            return;
        }

        var target = FindDropWall(source, point);
        if (target != null || !source.ContainsDropPoint(point))
            MoveVideoToWall(pane, target, point);
    }

    internal void MoveVideoToWall(BrowserPane pane, WallWindow? target, Point point, bool swapOccupied = true)
    {
        if (_closing || WallFor(pane) is not { } source || target == source || target is { IsDisposed: true })
            return;
        var targetCell = target is { Visible: true } ? CellAt(target, point) : null;
        if (swapOccupied && target != null && targetCell is { } destination &&
            target.Grid.GetControlFromPosition(destination.Column, destination.Row) is BrowserPane occupant)
        {
            SwapAcrossWalls(source, pane, target, occupant);
            PreferWall(target);
            ShowWall(target, activate: true);
            return;
        }
        if (target != null && target.Players.Count >= CapacityFor(target))
        {
            ShowStatus("目标视频墙已满。");
            return;
        }
        target ??= CreateWall(point);
        RemoveFromWall(source, pane);
        target.Players.Add(pane);
        if (UsesFixedGrid(target) && targetCell is { } cell &&
            target.Grid.GetControlFromPosition(cell.Column, cell.Row) == null)
            target.Grid.Controls.Add(pane, cell.Column, cell.Row);
        LayoutWall(target);
        PreferWall(target);
        ShowWall(target, activate: true);
        _log.Write("video_moved_between_walls", new { pane.Id, walls = _walls.Count });
    }

    private void SwapAcrossWalls(WallWindow source, BrowserPane pane, WallWindow target, BrowserPane occupant)
    {
        var sourceCell = source.Grid.GetCellPosition(pane);
        var targetCell = target.Grid.GetCellPosition(occupant);
        source.Grid.SuspendLayout();
        target.Grid.SuspendLayout();
        try
        {
            source.Players[source.Players.IndexOf(pane)] = occupant;
            target.Players[target.Players.IndexOf(occupant)] = pane;
            source.Grid.Controls.Remove(pane);
            target.Grid.Controls.Remove(occupant);
            source.Grid.Controls.Add(occupant, sourceCell.Column, sourceCell.Row);
            target.Grid.Controls.Add(pane, targetCell.Column, targetCell.Row);
            LayoutWall(source);
            LayoutWall(target);
        }
        finally
        {
            source.Grid.ResumeLayout(true);
            target.Grid.ResumeLayout(true);
        }
    }

    private void RemoveFromWall(WallWindow wall, BrowserPane pane)
    {
        wall.Players.Remove(pane);
        wall.Grid.Controls.Remove(pane);
        if (wall != _wallWindow && wall.Players.Count == 0)
            CloseWall(wall);
        else
            LayoutWall(wall);
    }

    private void CloseWall(WallWindow wall)
    {
        _walls.Remove(wall);
        if (_preferredWall == wall)
            _preferredWall = _walls.LastOrDefault();
        wall.ExitRequested = true;
        wall.Close();
        wall.Dispose();
    }
}
