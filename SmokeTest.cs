#if DEBUG
using System.Text.Json;
using System.Runtime.InteropServices;

namespace VideoWall115;

internal static class SmokeTest
{
    internal static int VerifyWallMaximize(string evidence)
    {
        var display = Screen.AllScreens.FirstOrDefault(screen => !screen.Primary && MainForm.IsPortrait(screen));
        if (display == null)
        {
            File.WriteAllText(evidence, "A portrait secondary display is required.");
            return 1;
        }
        using var wall = new WallWindow(new TableLayoutPanel(), _ => Task.CompletedTask) { Opacity = 0 };
        try
        {
            var area = display.WorkingArea;
            var requested = new Rectangle(area.Left + 40, area.Top + 40, area.Width * 2 / 3, area.Height * 2 / 3);
            wall.PlaceAt(requested);
            wall.Show();
            wall.CompletePlacement();
            wall.SetHasPlayers(true);
            var normal = wall.Bounds;
            var dpi = wall.DeviceDpi;
            var maximize = wall.Controls.OfType<Panel>().SelectMany(panel => panel.Controls.OfType<FlowLayoutPanel>())
                .SelectMany(panel => panel.Controls.OfType<Button>()).Single(button => button.Text == "□");
            maximize.PerformClick();
            Application.DoEvents();
            var actual = wall.Bounds;
            var maximized = wall.WindowState == FormWindowState.Maximized && !wall.Fullscreen && wall.ChromeVisible &&
                actual == area && Screen.FromControl(wall).DeviceName == display.DeviceName;
            maximize.PerformClick();
            Application.DoEvents();
            var restored = wall.WindowState == FormWindowState.Normal && wall.Bounds == normal;
            File.WriteAllText(evidence, JsonSerializer.Serialize(new { maximized, restored, dpi, actual, area }));
            return maximized && restored ? 0 : 1;
        }
        catch (Exception ex)
        {
            File.WriteAllText(evidence, ex.ToString());
            return 1;
        }
        finally
        {
            wall.ExitRequested = true;
            wall.Close();
        }
    }

    internal static int VerifyWallDisplays(Uri fixture, string evidence)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "115VideoWall-tests", Guid.NewGuid().ToString("N"));
        using var log = new RunLog(scratch);
        var landscape = Screen.AllScreens.FirstOrDefault(screen => !MainForm.IsPortrait(screen));
        var portrait = Screen.AllScreens.FirstOrDefault(MainForm.IsPortrait);
        if (landscape == null || portrait == null)
        {
            File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed = false, error = "Two display orientations are required." }));
            return 1;
        }
        var passed = false;
        int portraitDpi = 0;
        var layout = new WallGridSettings(false, 4, 2, DefaultMuted: true,
            DisplayOrder: [portrait.DeviceName, landscape.DeviceName]);
        var savedFile = new LocalJsonFile<LastPlayback>(scratch, "last-playback", log);
        var firstStage = Run(async main =>
        {
            Check(main.SaveWallGrid(layout), "Per-display settings can be saved.");
            for (var i = 1; i <= 11; i++)
                Check(await main.OpenDirectAsync(new Uri(fixture, $"/watch/wall-{i}").AbsoluteUri), "Open a fixture page.");
            await WaitAsync(() => Task.FromResult(main.Players.All(pane => pane.Core.Source.Contains("/watch/wall-"))));
            var walls = main.TestWalls;
            Check(walls.Length == 2 && walls[0].DisplayName == portrait.DeviceName &&
                  walls[0].Players.Count == 3 && walls[0].Grid.ColumnCount == 1 && walls[0].Grid.RowCount == 3 &&
                  walls[1].DisplayName == landscape.DeviceName && walls[1].Players.Count == 8 &&
                  walls[1].Grid.ColumnCount == 4 && walls[1].Grid.RowCount == 2,
                  "The preferred portrait display fills before the landscape wall opens.");
            Check(main.Players.All(pane => pane.Core.IsMuted), "New players use the saved mute preference.");
            portraitDpi = walls[0].DeviceDpi;
            Check(portrait.WorkingArea.Contains(walls[0].Bounds), "The scaled wall fits the portrait work area.");
            var button = main.Players[0].GroupMuteButton;
            button.PerformClick();
            Check(main.Players.All(pane => !pane.Core.IsMuted) && button.Icon == ToolbarIcon.VolumeAll,
                "The group mute button opens sound across both walls.");
            button.PerformClick();
            Check(main.Players.All(pane => pane.Core.IsMuted) && button.Icon == ToolbarIcon.MutedAll,
                "The same button mutes both walls again.");
            var playback = main.Players[0].GroupPlaybackButton;
            await WaitAsync(() => Task.FromResult(main.Players.All(pane => pane.Playing == false)));
            playback.PerformClick();
            await WaitAsync(() => Task.FromResult(main.Players.All(pane => pane.Playing == true) &&
                playback.Icon == ToolbarIcon.PauseAll));
            playback.PerformClick();
            await WaitAsync(() => Task.FromResult(main.Players.All(pane => pane.Playing == false) &&
                playback.Icon == ToolbarIcon.PlayAll));

            var settings = main.BrowserToolbar.Controls.OfType<FlowLayoutPanel>().SelectMany(panel => panel.Controls
                .OfType<ToolbarIconButton>()).Single(button => button.Icon == ToolbarIcon.Settings);
            var inspectedSettings = false;
            main.BeginInvoke((MethodInvoker)(() =>
            {
                var dialog = Application.OpenForms.OfType<Form>().Single(form => form.Text == "设置");
                var layoutTable = dialog.Controls.Find("SettingsContent", true).Single().Controls
                    .OfType<Panel>().Where(panel => panel.Visible).SelectMany(panel => panel.Controls
                    .OfType<TableLayoutPanel>()).Single();
                var buttonPanel = layoutTable.Controls.OfType<FlowLayoutPanel>()
                    .Single(panel => panel.Controls.OfType<Button>().Any(button => button.Text == "保存"));
                var save = buttonPanel.Controls.OfType<Button>().Single(button => button.Text == "保存");
                inspectedSettings = layoutTable.Controls.OfType<CheckBox>()
                    .Any(check => check.Text == "启动播放时默认静音" && check.Checked) &&
                    save.Width < layoutTable.Width / 2 && save.Height <= 50 &&
                    dialog.ClientRectangle.Contains(dialog.RectangleToClient(save.RectangleToScreen(save.ClientRectangle)));
                dialog.Close();
            }));
            settings.PerformClick();
            Check(inspectedSettings, "General settings show the saved mute option and a compact visible Save button.");
        });
        if (!firstStage)
            return 1;
        var saved = savedFile.Read();
        if (saved?.Walls?.Length != 2)
        {
            File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed = false, error = "Expected two saved walls." }));
            return 1;
        }
        passed = Run(async main =>
        {
            await WaitAsync(async () => await main.FileBrowser!.Core.ExecuteScriptAsync("window.USER_ID === 418") == "true");
            Check(await main.RestoreLastPlaybackAsync() == 11, "Eleven saved pages can be restored.");
            var walls = main.TestWalls;
            Check(walls.Length == 2 && walls[0].DisplayName == portrait.DeviceName && walls[0].Players.Count == 3 &&
                  walls[1].DisplayName == landscape.DeviceName && walls[1].Players.Count == 8,
                  "Restoration recreates the wall membership on the same displays.");
            var moved = walls[1];
            var players = moved.Players.ToArray();
            var area = portrait.WorkingArea;
            moved.Bounds = new Rectangle(area.Left + 80, area.Top + 100, 800, 650);
            await WaitAsync(() => Task.FromResult(main.TestWalls.Length == 4));
            var destination = main.TestWalls.Skip(1).ToArray();
            Check(destination.Select(wall => wall.Players.Count).SequenceEqual([3, 3, 2]) &&
                  destination.All(wall => wall.DisplayName == portrait.DeviceName && wall.Grid.ColumnCount == 1 &&
                    wall.Grid.RowCount == 3 && Screen.FromControl(wall).DeviceName == portrait.DeviceName) &&
                  destination.SelectMany(wall => wall.Players).SequenceEqual(players),
                  "A cross-display move splits the same browser panes into ordered batches on the destination.");
        });
        if (passed)
            File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed, portraitDpi,
                playbackStarted = false }, new JsonSerializerOptions { WriteIndented = true }));
        return passed ? 0 : 1;

        bool Run(Func<MainForm, Task> verify)
        {
            using var main = new MainForm(scratch, log, new SitePolicy(fixture)) { Opacity = 0, HideTestWalls = true };
            main.VideoWall.Opacity = 0;
            var success = false;
            main.Shown += async (_, _) =>
            {
                try
                {
                    await WaitAsync(() => Task.FromResult(main.FileBrowser?.View.CoreWebView2 != null));
                    await verify(main);
                    success = true;
                }
                catch (Exception ex)
                {
                    File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed = false, scratch, error = ex.ToString() }));
                }
                finally
                {
                    main.Close();
                }
            };
            Application.Run(main);
            return success;
        }
    }

    internal static int VerifyCloudCleanup(Uri fixture, string evidence)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "115VideoWall-tests", Guid.NewGuid().ToString("N"));
        using var log = new RunLog(scratch);
        using var main = new MainForm(scratch, log, new SitePolicy(fixture))
            { Opacity = 0, HideTestWalls = true, ShowInTaskbar = false };
        main.VideoWall.Opacity = 0;
        main.VideoWall.ShowInTaskbar = false;
        var passed = false;
        Application.ThreadException += (_, e) =>
        {
            File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed = false, scratch, error = e.Exception.ToString() }));
            main.Close();
        };
        main.Shown += async (_, _) =>
        {
            try
            {
                await WaitAsync(() => Task.FromResult(main.FileBrowser?.View.CoreWebView2?.Source == fixture.AbsoluteUri));
                var originalPage = main.FileBrowser!.Core.Source;
                var external = await main.OpenTabAsync(new Uri(fixture, "/external").AbsoluteUri);
                Check(external != null && main.SaveCleanupOptions(new(CleanupMode.Automatic, 20, true, ".srt")),
                    "The cloud cleanup fixture can enable the automatic rule.");
                var settings = main.BrowserToolbar.Controls.OfType<FlowLayoutPanel>()
                    .SelectMany(panel => panel.Controls.OfType<ToolbarIconButton>())
                    .Single(button => button.Icon == ToolbarIcon.Settings);
                var defaultOff = false;
                main.BeginInvoke((MethodInvoker)(() =>
                {
                    var dialog = Application.OpenForms.OfType<Form>().Single(form => form.Text == "设置");
                    dialog.Opacity = 0;
                    var table = dialog.Controls.Find("SettingsContent", true).Single().Controls.OfType<Panel>()
                        .Where(panel => panel.Visible).SelectMany(panel => panel.Controls.OfType<TableLayoutPanel>()).Single();
                    var play = table.Controls.OfType<CheckBox>().Single(box => box.Text == "云下载成功后自动播放");
                    var rename = table.Controls.OfType<CheckBox>().Single(box => box.Text == "下载成功后是否触发重命名视频文件");
                    var move = table.Controls.OfType<CheckBox>().Single(box => box.Text == "下载成功后是否触发移动视频文件");
                    var save = table.Controls.OfType<FlowLayoutPanel>().SelectMany(panel => panel.Controls.OfType<Button>())
                        .Single(button => button.Text == "保存");
                    defaultOff = !play.Checked && play.Visible && !move.Checked && move.Visible && !rename.Checked &&
                        rename.Visible && rename.Top >= play.Bottom && move.Top >= rename.Bottom &&
                        dialog.ClientRectangle.Contains(dialog.RectangleToClient(move.RectangleToScreen(move.ClientRectangle))) &&
                        dialog.ClientRectangle.Contains(
                        dialog.RectangleToClient(save.RectangleToScreen(save.ClientRectangle)));
                    play.Checked = true;
                    rename.Checked = true;
                    move.Checked = true;
                    table.Controls.OfType<CheckBox>().Single(box => box.Text == "启动播放时默认静音").Checked = true;
                    save.PerformClick();
                }));
                settings.PerformClick();
                var grid = new LocalJsonFile<WallGridSettings>(scratch, "wall-grid", log);
                Check(defaultOff && grid.Read() is { AutoPlayCloudDownloads: true, DefaultMuted: true,
                    PromptMoveCloudVideo: true, PromptRenameCloudVideo: true },
                    "General settings default all three cloud actions off and save them separately.");
                var address = (TextBox)main.BrowserToolbar.Controls.Find("BrowserAddress", true).Single();
                void SubmitMagnet(string hash = "0123456789abcdef0123456789abcdef01234567")
                {
                    address.Text = "magnet:?xt=urn:btih:" + hash;
                    SendMessage(address.Handle, 0x0100, new IntPtr((int)Keys.Enter), IntPtr.Zero);
                    SendMessage(address.Handle, 0x0101, new IntPtr((int)Keys.Enter), IntPtr.Zero);
                }
                SubmitMagnet();

                using var client = new HttpClient();
                await WaitAsync(async () =>
                    await client.GetStringAsync(new Uri(fixture, "/fixture-recycled")) == "[\"302\", \"303\"]");
                var target = await client.GetStringAsync(new Uri(fixture, "/files?cid=202"));
                var existing = await client.GetStringAsync(new Uri(fixture, "/files?cid=201"));
                Check(target.Contains("Feature.mp4") && target.Contains("Subtitle.srt") &&
                      existing.Contains("Old file.txt"), "Cleanup preserves the main video, subtitles and existing folders.");
                await WaitAsync(() => Task.FromResult(main.Players.Count == 1 && main.Players[0].Playing == true));
                Check(main.Players[0].Core.Source.EndsWith("/watch/wall-nested123") && main.Players[0].Core.IsMuted,
                    "The magnet opens the largest video across subfolders and follows default mute.");
                async Task<CloudMoveOverlay> WaitForPickerAsync(string id, bool rename = false)
                {
                    var selector = rename ? ".wall-rename-picker" : ".wall-move-picker";
                    await WaitAsync(async () => main.MoveOverlay is { Left: >= 0, Visible: true } overlay &&
                        await overlay.View.CoreWebView2.ExecuteScriptAsync(
                            $"document.querySelector('{selector}')?.dataset.target") == JsonSerializer.Serialize(id));
                    return main.MoveOverlay!;
                }
                var firstRename = await WaitForPickerAsync("503", true);
                Check(await firstRename.View.CoreWebView2.ExecuteScriptAsync(
                    "document.querySelector('.file-rename input').value === 'Full' && document.querySelector('[rel=ext_name]').textContent === '.mkv'") == "true",
                    "The rename prompt receives the selected video's base name and separate extension.");
                await firstRename.View.CoreWebView2.ExecuteScriptAsync("document.querySelector('.wall-rename-picker [btn=cancel]').click()");
                var firstPicker = await WaitForPickerAsync("503");
                Check(firstPicker.VerifiedFile.Name == "Full.mkv" &&
                    await client.GetStringAsync(new Uri(fixture, "/fixture-renamed")) == "{}",
                    "Cancelling rename offers the unchanged file for moving.");
                Check(firstPicker.View.CoreWebView2.IsMuted && firstPicker.View.CoreWebView2.Source.Contains("cid=205") &&
                    main.SelectedBrowser() == external && main.TabCount == 2,
                    "The picker targets the selected video in its nested folder and preserves the active browser tab.");
                main.SaveCleanupOptions(CleanupOptions.Default);
                SubmitMagnet();
                await WaitAsync(async () => await main.CloudBrowser!.Core.ExecuteScriptAsync(
                    "document.querySelector('[rel=con]').textContent.includes('任务已存在')") == "true");
                foreach (var type in new[] { "mousePressed", "mouseReleased" })
                    await external!.Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                        JsonSerializer.Serialize(new { type, x = 25, y = 80, button = "left", clickCount = 1 }));
                await WaitAsync(() => Task.FromResult(main.Players.Count == 2 && main.Players[1].Playing == true));
                Check(main.Players[1].Core.Source.EndsWith("/watch/wall-single123") && main.Players[1].Core.IsMuted,
                    "ED2K waits for a new row, skips non-video entries and opens the first new video.");
                Check(main.MoveOverlay == firstPicker &&
                    await client.GetStringAsync(new Uri(fixture, "/fixture-moved")) == "[]",
                    "The next download cannot replace the open picker or confirm a move.");
                await firstPicker.View.CoreWebView2.ExecuteScriptAsync("document.querySelector('.wall-move-picker [btn=close]').click()");
                var secondRename = await WaitForPickerAsync("802", true);
                await secondRename.View.CoreWebView2.ExecuteScriptAsync("""
                    document.querySelector('.file-rename input').value = 'New title';
                    document.querySelector('.wall-rename-picker [btn=confirm]').click();
                    """);
                var secondPicker = await WaitForPickerAsync("802");
                Check(secondPicker.VerifiedFile.Name == "New title.mkv" &&
                    await client.GetStringAsync(new Uri(fixture, "/fixture-renamed")) == "{\"802\": \"New title.mkv\"}",
                    "The move prompt waits for the delayed rename and retains the original file ID.");
                Check(firstPicker.IsDisposed && await client.GetStringAsync(new Uri(fixture, "/fixture-moved")) == "[]",
                    "Cancelling the first picker leaves the file untouched.");
                await secondPicker.View.CoreWebView2.ExecuteScriptAsync("document.querySelector('.wall-move-picker [btn=confirm]').click()");
                await WaitAsync(() => Task.FromResult(main.MoveOverlay == null));
                Check(await client.GetStringAsync(new Uri(fixture, "/fixture-moved")) == "[\"802\"]",
                    "Only the explicit simulated confirmation moves a file.");
                using var reader = new StreamReader(File.Open(Directory.GetFiles(log.DirectoryPath!, "*.jsonl").Single(),
                    FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                var events = reader.ReadToEnd().Split('\n');
                Check(events.Count(line => line.Contains("cloud_move_presented")) == 2 &&
                    events.Count(line => line.Contains("cloud_rename_presented")) == 2 &&
                    Array.FindIndex(events, line => line.Contains("cloud_playback_requested")) <
                    Array.FindIndex(events, line => line.Contains("cloud_rename_queued")) &&
                    !events.Any(line => line.Contains("New title")),
                    "Playback precedes rename, duplicate tasks are ignored, and file names stay out of logs.");
                Check(events.Count(line => line.Contains("cloud_playback_matched") &&
                      line.Contains("\"source\":\"first_page\"")) == 2 && events.Any(line => line.Contains("waiting_for_file")) &&
                      await client.GetStringAsync(new Uri(fixture, "/fixture-ed2k-lookups")) == "0",
                    "Autoplay scans the first page without requiring a task lookup, including delayed ED2K files.");
                Check(main.FileBrowser.Core.Source == originalPage && main.SelectedBrowser() == external && main.TabCount == 2,
                    "Cloud cleanup and autoplay leave the foreground tabs unchanged.");
                var moveOnly = grid.Read()! with { AutoPlayCloudDownloads = false, PromptRenameCloudVideo = false };
                Check(main.SaveWallGrid(moveOnly), "Move prompting can be enabled without playback.");
                SubmitMagnet("1123456789abcdef0123456789abcdef01234567");
                var thirdPicker = await WaitForPickerAsync("501");
                Check(main.Players.Count == 2 && main.SelectedBrowser() == external,
                    "Move-only mode does not create a player or select a different browser tab.");
                Check(main.SaveWallGrid(moveOnly with { PromptMoveCloudVideo = false }), "Move prompting can be disabled.");
                await WaitAsync(() => Task.FromResult(thirdPicker.IsDisposed && main.MoveOverlay == null));
                Check(await client.GetStringAsync(new Uri(fixture, "/fixture-moved")) == "[\"802\"]",
                    "Turning off move prompting cancels the open picker without moving the file.");
                Check(main.SaveWallGrid(moveOnly with { PromptMoveCloudVideo = false, PromptRenameCloudVideo = true }),
                    "Rename prompting can be enabled on its own.");
                SubmitMagnet("2123456789abcdef0123456789abcdef01234567");
                var renameOnly = await WaitForPickerAsync("901", true);
                await renameOnly.View.CoreWebView2.ExecuteScriptAsync("document.querySelector('.wall-rename-picker [btn=close]').click()");
                await WaitAsync(() => Task.FromResult(main.MoveOverlay == null));
                Check(main.Players.Count == 2 && main.SelectedBrowser() == external &&
                    await client.GetStringAsync(new Uri(fixture, "/fixture-moved")) == "[\"802\"]",
                    "Rename-only mode neither plays nor moves a file.");
                Check(main.SaveWallGrid(moveOnly with { PromptRenameCloudVideo = true }), "Enable both prompts.");
                SubmitMagnet("4123456789abcdef0123456789abcdef01234567");
                var unchanged = await WaitForPickerAsync("902", true);
                Check(await unchanged.View.CoreWebView2.ExecuteScriptAsync("""
                    document.querySelector('.wall-rename-picker [btn=confirm]').click();
                    document.videoWallFilePrompt.kept === true && !document.videoWallFilePrompt.sent
                    """) == "true", "Confirming the unchanged name skips the rename request.");
                var kept = await WaitForPickerAsync("902");
                Check(kept.VerifiedFile.Name == "Keep.name.mp4" &&
                    await client.GetStringAsync(new Uri(fixture, "/fixture-renamed")) == "{\"802\": \"New title.mkv\"}" &&
                    await client.GetStringAsync(new Uri(fixture, "/fixture-moved")) == "[\"802\"]",
                    "Unchanged confirmation offers the original file without a write.");
                await kept.View.CoreWebView2.ExecuteScriptAsync("document.querySelector('.wall-move-picker [btn=close]').click()");
                await WaitAsync(() => Task.FromResult(main.MoveOverlay == null));
                Check(main.SaveWallGrid(moveOnly with { AutoPlayCloudDownloads = true, PromptRenameCloudVideo = true }) &&
                    main.SaveCleanupOptions(new(CleanupMode.Automatic, 20, true, ".srt")),
                    "Enable all actions for the same multi-file magnet.");
                SubmitMagnet("3123456789abcdef0123456789abcdef01234567");
                const string multiVideo = "9007199254740993123";
                var multiRename = await WaitForPickerAsync(multiVideo, true);
                Check(main.Players.Count == 3 && main.Players[2].Core.Source.EndsWith("/watch/wall-main12345") &&
                    await client.GetStringAsync(new Uri(fixture, "/fixture-recycled")) == "[\"302\", \"303\", \"601\", \"602\"]",
                    "Playback selects the main video and the two small files are recycled before editing the folder.");
                await multiRename.View.CoreWebView2.ExecuteScriptAsync("""
                    document.querySelector('.file-rename input').value = 'New main';
                    document.querySelector('.wall-rename-picker [btn=confirm]').click();
                    """);
                var multiPicker = await WaitForPickerAsync(multiVideo);
                Check(multiPicker.VerifiedFile is { ParentId: "206", Name: "New main.mp4", PickCode: "refreshed123" }
                    && main.SelectedBrowser() == external &&
                    await client.GetStringAsync(new Uri(fixture, "/fixture-moved")) == "[\"802\"]",
                    "A delayed rename without a callback still offers the exact video, without moving it.");
                await multiPicker.View.CoreWebView2.ExecuteScriptAsync("document.querySelector('.wall-move-picker [btn=close]').click()");
                await WaitAsync(() => Task.FromResult(main.MoveOverlay == null));
                var followup = reader.ReadToEnd();
                Check(followup.Contains("cloud_cleanup_finished\",\"details\":{\"success\":true,\"count\":2") &&
                    followup.Contains("cloud_rename_verified") && followup.Contains("\"callback\":false") &&
                    !followup.Contains("New main") && !followup.Contains(multiVideo),
                    "Read-back confirms cleanup and rename without logging personal file details.");
                Check(fixture.IsLoopback, "Recycle failure probes require the isolated local fixture.");
                var worker = main.CloudBrowser!.Core;
                var cleanup = new CloudCleanupClient(worker, new SitePolicy(fixture), log);
                Check(!await cleanup.RecycleAsync("207", [new("701", "207", "Rejected.txt", 120)], default),
                    "A rejected recycle response is not a success.");
                await worker.ExecuteScriptAsync("window.UA$ = undefined");
                Check(!await cleanup.RecycleAsync("208", [new("702", "208", "Still here.txt", 120)], default),
                    "Even when the web client is absent, a positive receipt alone cannot prove removal.");
                var failures = reader.ReadToEnd();
                Check(failures.Contains("\"code\":\"800007\"") && failures.Contains("\"remaining\":1") &&
                    !failures.Contains("private fixture error") &&
                    await client.GetStringAsync(new Uri(fixture, "/fixture-recycle-attempts")) ==
                        "[\"202\", \"206\", \"207\", \"208\"]",
                    "Failures log only diagnostic codes and counts and never trigger another write.");
                passed = true;
                File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed, simulatedPlayers = main.Players.Count,
                    cleanup = true, settings = true, magnet = true, ed2k = true, firstPage = true, foregroundUnchanged = true,
                    moveQueue = true, moveCancel = true, simulatedMove = true, moveOnly = true,
                    renameOnly = true, renameCancel = true, unchangedBeforeMove = true, renamedBeforeMove = true,
                    multiFileCleanup = true, renameWithoutCallback = true, recycleFailureChecks = true }));
            }
            catch (Exception ex)
            {
                File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed, scratch, error = ex.ToString() }));
            }
            finally
            {
                main.Close();
            }
        };
        Application.Run(main);
        return passed ? 0 : 1;
    }

    internal static int VerifyHistoryWindow(Uri fixture, string evidence)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "115VideoWall-tests", Guid.NewGuid().ToString("N"));
        using var log = new RunLog(scratch);
        var address = new Uri(fixture, "/query-page?q=history").AbsoluteUri;
        using (var data = new BrowserDataStore(scratch, log))
            data.RecordVisit(address, "History example");
        using var main = new MainForm(scratch, log, new SitePolicy(fixture));
        var passed = false;
        main.Shown += async (_, _) =>
        {
            try
            {
                await WaitAsync(() => Task.FromResult(main.FileBrowser?.View.CoreWebView2?.Source == fixture.AbsoluteUri));
                var button = main.BrowserToolbar.Controls.OfType<FlowLayoutPanel>()
                    .SelectMany(panel => panel.Controls.OfType<ToolbarIconButton>())
                    .Single(icon => icon.Icon == ToolbarIcon.History);
                button.PerformClick();
                var history = Application.OpenForms.OfType<BrowserLibraryWindow>().Single();
                var grid = (DataGridView)history.Controls.Find("LibraryPages", true).Single();
                var row = grid.Rows.Cast<DataGridViewRow>().Single(item => item.Tag is BrowserPage { Title: "History example" });
                grid.CurrentCell = row.Cells[0];
                row.Selected = true;
                var open = history.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>()
                    .Single(item => item.Text == "打开");
                open.PerformClick();
                await WaitAsync(() => Task.FromResult(main.TabCount == 2 &&
                    main.SelectedBrowser()?.View.CoreWebView2?.Source == address));
                Check(history.Visible && !history.Modal, "The Open button keeps the history window open.");

                var doubleClick = typeof(DataGridView).GetMethod("OnCellDoubleClick",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
                doubleClick.Invoke(grid, [new DataGridViewCellEventArgs(0, row.Index)]);
                await WaitAsync(() => Task.FromResult(main.TabCount == 3 &&
                    main.SelectedBrowser()?.View.CoreWebView2?.Source == address));
                Check(history.Visible && !history.IsDisposed, "Double-click keeps the history window open.");
                button.PerformClick();
                Check(Application.OpenForms.OfType<BrowserLibraryWindow>().Count() == 1,
                    "The toolbar reuses the existing history window.");
                history.Close();
                Check(history.IsDisposed && main.TabCount == 3, "Closing history leaves the opened tabs intact.");
                passed = true;
                File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed, opened = 2, players = main.Players.Count }));
            }
            catch (Exception ex)
            {
                File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed, error = ex.ToString() }));
            }
            finally
            {
                main.Close();
            }
        };
        Application.Run(main);
        return passed ? 0 : 1;
    }

    internal static int VerifyBrowserTabSession(Uri fixture, string evidence)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "115VideoWall-tests", Guid.NewGuid().ToString("N"));
        using var log = new RunLog(scratch);
        var ordinary = new Uri(fixture, "/query-page?q=session").AbsoluteUri;
        var another = new Uri(fixture, "/external").AbsoluteUri;
        string[] expected = [ordinary, another, ordinary];
        try
        {
            RunStage(async main =>
            {
                foreach (var address in expected)
                    Check(await main.OpenTabAsync(address, select: false) != null, "The fixture tab opens.");
                await WaitAsync(() => Task.FromResult(main.TabCount == 4));
            });
            var session = new LocalJsonFile<BrowserTabSession>(scratch, "last-browser-tabs", log);
            Check(session.Read()?.Addresses.SequenceEqual(expected) == true,
                "Only regular browser tabs are persisted, in order including repeated URLs.");
            Check(session.TryWrite(new BrowserTabSession([..expected, new Uri(fixture, "/watch/1").AbsoluteUri])),
                "The fixture can add a player address to verify the restore filter.");
            RunStage(async main =>
            {
                var restore = main.BrowserToolbar.Controls.OfType<FlowLayoutPanel>()
                    .SelectMany(panel => panel.Controls.OfType<ToolbarIconButton>())
                    .Single(button => button.Icon == ToolbarIcon.RestoreTabs);
                await WaitAsync(() => Task.FromResult(restore.Enabled));
                restore.PerformClick();
                await WaitAsync(() => Task.FromResult(restore.Enabled && main.TabCount == 4));
                var tabs = main.Controls.OfType<BrowserTabs>().Single();
                await WaitAsync(() => Task.FromResult(tabs.Pages.Skip(1).Select(tab =>
                    (tab.Tag as BrowserPane)?.View.CoreWebView2?.Source).SequenceEqual(expected)));
                Check(main.SelectedBrowser() == main.FileBrowser && main.Players.Count == 0,
                    "Restoration keeps the current tab selected and excludes player addresses.");
                restore.PerformClick();
                await WaitAsync(() => Task.FromResult(restore.Enabled));
                Check(main.TabCount == 4, "Clicking restore again creates no extra copies.");
            });
            File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed = true, restored = 3, players = 0 }));
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed = false, error = ex.ToString() }));
            return 1;
        }

        void RunStage(Func<MainForm, Task> action)
        {
            using var main = new MainForm(scratch, log, new SitePolicy(fixture)) { Opacity = 0 };
            Exception? error = null;
            main.Shown += async (_, _) =>
            {
                try
                {
                    await WaitAsync(() => Task.FromResult(main.FileBrowser?.View.CoreWebView2?.Source == fixture.AbsoluteUri));
                    await action(main);
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                finally
                {
                    main.Close();
                }
            };
            Application.Run(main);
            if (error != null)
                throw new InvalidOperationException("Browser-session test stage failed.", error);
        }
    }

    internal static int VerifyMuteSettings(string evidence)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "115VideoWall-tests", Guid.NewGuid().ToString("N"));
        using var log = new RunLog(scratch);
        var file = new LocalJsonFile<WallGridSettings>(scratch, "wall-grid", log);
        File.WriteAllText(Path.Combine(scratch, "wall-grid.json"), """{"Automatic":true,"Columns":3,"Rows":2}""");
        using var main = new MainForm(scratch, log, new SitePolicy(new Uri("http://127.0.0.1:1/")));
        main.Opacity = main.VideoWall.Opacity = 0;
        var passed = false;
        main.Shown += async (_, _) =>
        {
            try
            {
                await WaitAsync(() => Task.FromResult(main.FileBrowser?.View.CoreWebView2 != null));
                var environment = main.FileBrowser!.Core.Environment;
                var first = main.AddTestPlayer();
                var second = main.AddTestPlayer();
                await first.InitializeAsync(environment);
                await second.InitializeAsync(environment);
                Check(!first.Core.IsMuted && !second.Core.IsMuted && file.Read() is { DefaultMuted: false },
                    "Existing settings start all new players unmuted.");

                Check(main.SaveWallGrid(new WallGridSettings(true, 3, 2, DefaultMuted: true)) &&
                      file.Read() is { DefaultMuted: true }, "The default mute preference is persisted.");
                var third = main.AddTestPlayer();
                await third.InitializeAsync(environment);
                Check(third.Core.IsMuted && !second.Core.IsMuted,
                    "The saved preference mutes new players only.");

                await main.ToggleBossModeAsync();
                Check(!main.Visible && first.Core.IsMuted && second.Core.IsMuted && third.Core.IsMuted,
                    "The boss key hides windows and mutes every player.");
                Check(main.SaveWallGrid(new WallGridSettings(true, 3, 2)), "Default mute can be turned off.");
                var pending = main.AddTestPlayer();
                Check(pending.IsMuted, "A player added while hidden starts temporarily muted.");
                await main.ToggleBossModeAsync();
                await pending.InitializeAsync(environment);
                Check(main.Visible && !first.Core.IsMuted && !second.Core.IsMuted && third.Core.IsMuted &&
                      !pending.Core.IsMuted, "Restoration keeps each player's own mute state, including pending players.");
                passed = true;
                File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed, playbackStarted = false }));
            }
            catch (Exception ex)
            {
                File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed, error = ex.ToString() }));
            }
            finally
            {
                main.Close();
            }
        };
        Application.Run(main);
        return passed ? 0 : 1;
    }

    internal static int VerifyWindowMoves(string evidence)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "115VideoWall-tests", Guid.NewGuid().ToString("N"));
        using var log = new RunLog(scratch);
        using var main = new MainForm(scratch, log, new SitePolicy(new Uri("http://127.0.0.1:1/")));
        main.Opacity = 0;
        main.VideoWall.Opacity = 0;
        try
        {
            main.Show();
            var first = main.AddTestPlayer();
            var second = main.AddTestPlayer();
            var wall = main.VideoWall;
            var drop = first.PointToClient(second.PointToScreen(new Point(30, 80)));
            SendMessage(first.DragTitle.Handle, 0x0201, new IntPtr(1), new IntPtr(10 | (10 << 16)));
            SendMessage(first.Handle, 0x0202, IntPtr.Zero,
                new IntPtr((drop.X & 0xFFFF) | ((drop.Y & 0xFFFF) << 16)));
            Check(wall.Players[0] == second && wall.Players[1] == first &&
                  wall.Grid.GetColumn(first) == 1 && wall.Grid.GetColumn(second) == 0,
                "Dragging a title to another tile swaps cells without replacing either pane.");

            Check(main.SaveWallGrid(new WallGridSettings(false, 3, 2, PortraitColumns: 3, PortraitRows: 2)),
                "A fixed grid can be enabled.");
            var grid = wall.Grid;
            var widths = grid.GetColumnWidths();
            var heights = grid.GetRowHeights();
            var emptyCell = grid.PointToScreen(new Point(widths[0] + widths[1] + widths[2] / 2,
                heights[0] + heights[1] / 2));
            drop = second.PointToClient(emptyCell);
            SendMessage(second.DragTitle.Handle, 0x0201, new IntPtr(1), new IntPtr(10 | (10 << 16)));
            Check(!Application.OpenForms.OfType<VideoDragPreview>().Any(), "Pressing a title alone shows no preview.");
            SendMessage(second.Handle, 0x0200, new IntPtr(1),
                new IntPtr((drop.X & 0xFFFF) | ((drop.Y & 0xFFFF) << 16)));
            var preview = Application.OpenForms.OfType<VideoDragPreview>().Single();
            var previewStart = preview.Location;
            var nextX = drop.X - 30;
            SendMessage(second.Handle, 0x0200, new IntPtr(1),
                new IntPtr((nextX & 0xFFFF) | ((drop.Y & 0xFFFF) << 16)));
            Check(preview.Visible && preview.Opacity < 1 && preview.Location != previewStart && second.Capture,
                "A translucent preview follows the pointer while the source keeps mouse capture.");
            SendMessage(second.Handle, 0x0202, IntPtr.Zero,
                new IntPtr((drop.X & 0xFFFF) | ((drop.Y & 0xFFFF) << 16)));
            Check(preview.IsDisposed && grid.GetControlFromPosition(2, 1) == second && grid.GetControlFromPosition(0, 0) == null,
                "A fixed grid keeps a video in the empty cell where it was dropped.");
            SendMessage(second.DragTitle.Handle, 0x0201, new IntPtr(1), new IntPtr(10 | (10 << 16)));
            SendMessage(second.Handle, 0x0200, new IntPtr(1), new IntPtr(80 | (70 << 16)));
            var canceled = Application.OpenForms.OfType<VideoDragPreview>().Single();
            second.Capture = false;
            Check(canceled.IsDisposed && grid.GetControlFromPosition(2, 1) == second,
                "Losing mouse capture removes the preview without a drop.");
            var third = main.AddTestPlayer();
            Check(grid.GetControlFromPosition(0, 0) == third && grid.GetControlFromPosition(1, 0) == first &&
                  grid.GetControlFromPosition(2, 1) == second,
                "The next player fills the first gap without moving existing players.");

            drop = second.PointToClient(third.PointToScreen(new Point(30, 80)));
            SendMessage(second.DragTitle.Handle, 0x0201, new IntPtr(1), new IntPtr(10 | (10 << 16)));
            SendMessage(second.Handle, 0x0202, IntPtr.Zero,
                new IntPtr((drop.X & 0xFFFF) | ((drop.Y & 0xFFFF) << 16)));
            Check(grid.GetControlFromPosition(0, 0) == second && grid.GetControlFromPosition(2, 1) == third,
                "Dragging onto an occupied fixed cell swaps the two exact cells.");

            main.HideTestWalls = true;
            main.MoveVideoToWall(third, null, wall.Location);
            var other = (WallWindow)third.FindForm()!;
            var destination = third.PointToScreen(new Point(30, 80));
            main.MoveVideoToWall(second, other, destination);
            Check(grid.GetControlFromPosition(0, 0) == third && other.Grid.GetControlFromPosition(0, 0) == second,
                "Dragging onto an occupied cell on another wall swaps the original panes.");
            main.MoveVideoToWall(second, wall, third.PointToScreen(new Point(30, 80)));

            first.MoveButton.PerformClick();
            var detached = first.Popout ?? throw new InvalidOperationException("No independent window opened.");
            Check(detached.Owner == null && GetWindow(detached.Handle, 4) == IntPtr.Zero,
                "The independent window has no native owner.");
            Check(grid.GetControlFromPosition(1, 0) == null && grid.GetControlFromPosition(0, 0) == second,
                "Removing a pane in a fixed grid leaves its cell empty.");
            main.WindowState = FormWindowState.Minimized;
            Check(IsWindowVisible(detached.Handle) && detached.WindowState == FormWindowState.Normal,
                "Minimizing the main window leaves the detached window visible.");
            main.Close();
            Check(detached.IsDisposed && first.IsDisposed, "Exiting closes the independent window explicitly.");
            File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed = true, playbackStarted = false }));
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed = false, error = ex.ToString() }));
            return 1;
        }
        finally
        {
            if (!main.IsDisposed)
                main.Close();
        }
    }

    internal static int VerifyOverlay(string evidence)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "115VideoWall-tests", Guid.NewGuid().ToString("N"));
        using var log = new RunLog(scratch);
        using var window = new Form { ShowInTaskbar = false, Opacity = 0 };
        var pane = new BrowserPane(1, log);
        window.Controls.Add(pane);
        try
        {
            window.Show();
            pane.MakePlayer(muted: true);
            pane.SetWallFullscreen(true);
            var originalSize = pane.View.Bounds;
            Check(!pane.ToolbarVisible, "Fullscreen initially hides the toolbar.");
            var point = new Point(50, 100);
            pane.UpdateWallHover(point, 100);
            pane.UpdateWallHover(point, 1099);
            Check(pane.ToolbarVisible, "The stationary pointer shows the toolbar until the deadline.");
            pane.UpdateWallHover(point, 1100);
            pane.UpdateWallHover(point, 1200);
            Check(!pane.ToolbarVisible, "A stationary pointer hides without repeatedly reopening the toolbar.");
            pane.UpdateWallHover(new Point(51, 100), 1300);
            Check(pane.ToolbarVisible && pane.View.Bounds == originalSize, "Mouse movement shows the overlay without resizing.");
            pane.UpdateWallHover(null, 1500);
            pane.UpdateWallHover(null, 2499);
            Check(pane.ToolbarVisible, "Pointer exit keeps the one-second delay.");
            pane.UpdateWallHover(null, 2500);
            Check(!pane.ToolbarVisible, "The toolbar hides after the pointer exits.");
            pane.SetWallFullscreen(false);
            Check(pane.ToolbarVisible, "The normal window retains its visible toolbar.");
            File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed = true, playbackStarted = false }));
            return 0;
        }
        catch (Exception ex)
        {
            File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed = false, error = ex.ToString() }));
            return 1;
        }
    }

    internal static int VerifyPlaybackResume(Uri fixture, string evidence)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "115VideoWall-tests", Guid.NewGuid().ToString("N"));
        using var log = new RunLog(scratch);
        using var window = new Form { Text = "Playback position test", ClientSize = new Size(640, 420), ShowInTaskbar = false };
        var pane = new BrowserPane(1, log);
        window.Controls.Add(pane);
        var passed = false;
        window.Shown += async (_, _) =>
        {
            try
            {
                var env = await Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(
                    userDataFolder: Path.Combine(scratch, "webview-profile"));
                await pane.InitializeAsync(env);
                pane.Core.NavigationStarting += (_, _) => pane.ResetPlaybackSample();
                var player = new Uri(fixture, "/watch/1").AbsoluteUri;
                pane.Core.Navigate(player);
                await WaitAsync(async () => await pane.RunInPageAsync(
                    "Boolean(document.querySelector('video')?.seekable.length)"));
                await pane.Core.ExecuteScriptAsync("const v = document.querySelector('video'); v.pause(); v.currentTime = 6.25;");
                await WaitAsync(async () => Math.Abs(await TimeAsync(pane) - 6.25) < 0.5);
                await pane.SyncPlaybackAsync();
                Check(pane.PlaybackPosition is > 5.75 and < 6.75, "The player samples the current position.");
                var file = new LocalJsonFile<LastPlayback>(scratch, "last-playback", log);
                Check(file.TryWrite(new LastPlayback([player], new() { [player] = pane.PlaybackPosition!.Value })),
                    "The sampled position is written to disk.");
                var saved = file.Read();
                var seconds = saved?.Positions?[player] ?? throw new InvalidOperationException("Missing saved position.");
                var reloaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                void OnReload(object? sender, Microsoft.Web.WebView2.Core.CoreWebView2NavigationCompletedEventArgs e) =>
                    reloaded.TrySetResult(e.IsSuccess);
                pane.Core.NavigationCompleted += OnReload;
                pane.Core.Reload();
                Check(await reloaded.Task.WaitAsync(TimeSpan.FromSeconds(10)), "The playback page reloads.");
                pane.Core.NavigationCompleted -= OnReload;
                await WaitAsync(async () => await pane.RunInPageAsync(
                    "Boolean(document.querySelector('video')?.seekable.length)"));
                await pane.Core.ExecuteScriptAsync("document.querySelector('video').pause();");
                Check(await TimeAsync(pane) < 2, "The reopened playback page starts near zero without local resume.");
                Check(await pane.ResumeAtAsync(seconds), "The player accepts the resume position.");
                var resumed = await TimeAsync(pane);
                Check(Math.Abs(resumed - seconds) < 1, "The video resumes near its saved timestamp.");
                var legacy = JsonSerializer.Deserialize<LastPlayback>(JsonSerializer.Serialize(new { Addresses = new[] { player } }));
                Check(legacy?.Addresses.Length == 1 && legacy.Positions == null,
                    "Old address-only lists are still readable.");
                passed = true;
                File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed, seconds, resumed, legacyReadable = true }));
            }
            catch (Exception ex)
            {
                File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed, error = ex.ToString() }));
            }
            finally
            {
                window.Close();
            }
        };
        Application.Run(window);
        return passed ? 0 : 1;
    }

    internal static int Run(Uri fixture, string evidence)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "115VideoWall-tests", Guid.NewGuid().ToString("N"));
        var exitCode = 1;
        using var log = new RunLog(scratch);
        using var main = new MainForm(scratch, log, new SitePolicy(fixture));
        main.Shown += async (_, _) =>
        {
            try
            {
                await WaitAsync(async () => main.FileBrowser?.View.CoreWebView2 != null &&
                    await main.FileBrowser.Core.ExecuteScriptAsync("Boolean(document.getElementById('one'))") == "true");

                var toolbar = main.BrowserToolbar;
                var icons = toolbar.Controls.OfType<FlowLayoutPanel>()
                    .SelectMany(group => group.Controls.OfType<ToolbarIconButton>()).ToArray();
                Check(icons.Length == 15 && icons.All(button => button.Text.Length == 0 &&
                      button.Width <= 32 && button.Height <= 32 &&
                      button.PointToScreen(Point.Empty).Y == icons[0].PointToScreen(Point.Empty).Y),
                      "Browser toolbar has 15 small icon-only buttons on one line.");
                var toolbarPreview = Path.ChangeExtension(evidence, ".toolbar.png");
                using (var preview = new Bitmap(toolbar.Width, toolbar.Height))
                {
                    toolbar.DrawToBitmap(preview, new Rectangle(Point.Empty, toolbar.Size));
                    preview.Save(toolbarPreview);
                }

                var file = main.FileBrowser!;
                await file.Core.ExecuteScriptAsync("document.getElementById('one').click()");
                await WaitAsync(() => Task.FromResult(main.Players.Count == 1));
                await file.Core.ExecuteScriptAsync("document.getElementById('two').click()");
                await WaitAsync(() => Task.FromResult(main.Players.Count == 2));
                var first = main.Players[0];
                var second = main.Players[1];
                await WaitAsync(async () => await TimeAsync(first) > 0.25 && await TimeAsync(second) > 0.25);
                await WaitAsync(async () =>
                    await first.Core.ExecuteScriptAsync("document.body.dataset.webFullscreen") == "\"true\"" &&
                    await second.Core.ExecuteScriptAsync("document.body.dataset.webFullscreen") == "\"true\"");
                Check(await first.Core.ExecuteScriptAsync("document.body.dataset.fullscreenClicks") == "\"1\"" &&
                      await second.Core.ExecuteScriptAsync("document.body.dataset.fullscreenClicks") == "\"0\"",
                      "Web fullscreen is opened once and leaves an already enabled page alone.");
                await WaitAsync(async () =>
                    await first.Core.ExecuteScriptAsync("document.body.dataset.promoClosed") == "\"1\"" &&
                    await second.Core.ExecuteScriptAsync("document.body.dataset.promoClosed") == "\"1\"");
                Check(await first.Core.ExecuteScriptAsync("document.body.dataset.otherClosed") == "\"0\"",
                    "The promotion watcher does not close unrelated controls.");
                await WaitAsync(() => Task.FromResult(first.PlaybackButton.Icon == ToolbarIcon.Pause &&
                    second.PlaybackButton.Icon == ToolbarIcon.Pause));
                second.GroupPlaybackButton.PerformClick();
                await WaitAsync(async () => await PausedAsync(first) && await PausedAsync(second) &&
                    first.PlaybackButton.Icon == ToolbarIcon.Play && second.GroupPlaybackButton.Icon == ToolbarIcon.PlayAll);
                first.GroupPlaybackButton.PerformClick();
                await WaitAsync(async () => !await PausedAsync(first) && !await PausedAsync(second) &&
                    first.GroupPlaybackButton.Icon == ToolbarIcon.PauseAll);
                var playerToolbar = Control.FromHandle(first.ToolbarHandle)!;
                var playerToolbarPreview = Path.ChangeExtension(evidence, ".player-toolbar.png");
                using (var preview = new Bitmap(playerToolbar.Width, playerToolbar.Height))
                {
                    playerToolbar.DrawToBitmap(preview, new Rectangle(Point.Empty, playerToolbar.Size));
                    preview.Save(playerToolbarPreview);
                }
                var window = main.VideoWall;
                Check(window.Visible && main.Visible && window.Owner == null,
                      "The file browser and wall are independent top-level windows.");
                var wallBounds = window.Bounds;
                var fileBounds = main.Bounds;
                var wallDocumentId = await first.Core.ExecuteScriptAsync("document.body.dataset.documentId");
                window.HandleShortcut(Keys.F11);
                await WaitAsync(() => Task.FromResult(window.Fullscreen && first.Parent!.ClientSize == window.ClientSize));
                Check(window.Bounds == Screen.FromControl(window).Bounds &&
                      !window.ChromeVisible && !first.ToolbarVisible && !second.ToolbarVisible &&
                      main.Visible && main.Bounds == fileBounds, "Immersive wall fills its monitor without changing the file window.");
                var firstPoint = first.PointToScreen(new Point(20, 100));
                var secondPoint = second.PointToScreen(new Point(20, 100));
                var videoBounds = first.View.Bounds;
                var startHover = Environment.TickCount64;
                main.UpdateWallPointer(firstPoint, startHover);
                Check(first.ToolbarVisible && !second.ToolbarVisible &&
                      first.View.Bounds == videoBounds, "Hover reveals only the targeted overlay without resizing its video.");
                Check(ChildWindowFromPointEx(first.Handle, new Point(28, 14), 1) == first.ToolbarHandle,
                      "The native toolbar sits above WebView2 and receives clicks.");
                main.UpdateWallPointer(secondPoint, startHover + 50);
                Check(first.ToolbarVisible && second.ToolbarVisible, "Switching video starts the first toolbar's hide delay.");
                main.UpdateWallPointer(secondPoint, startHover + 1049);
                Check(first.ToolbarVisible, "The toolbar remains visible just before the one-second deadline.");
                main.UpdateWallPointer(secondPoint, startHover + 1050);
                Check(!first.ToolbarVisible && !second.ToolbarVisible &&
                      first.View.Bounds == videoBounds, "Both the departed and the stationary toolbars hide after one second.");
                main.UpdateWallPointer(new Point(secondPoint.X + 3, secondPoint.Y), startHover + 1200);
                Check(second.ToolbarVisible, "Moving again reveals the toolbar.");
                main.UpdateWallPointer(null, startHover + 1300);
                main.UpdateWallPointer(null, startHover + 2300);
                Check(!first.ToolbarVisible && !second.ToolbarVisible, "Leaving the wall hides all its tile controls.");
                window.HandleShortcut(Keys.Escape);
                Check(!window.Fullscreen && window.Bounds == wallBounds &&
                      window.ChromeVisible && first.ToolbarVisible && second.ToolbarVisible &&
                      wallDocumentId == await first.Core.ExecuteScriptAsync("document.body.dataset.documentId"),
                      "Leaving fullscreen restores the size, controls and live playback document.");
                Check(await first.Core.ExecuteScriptAsync("document.body.dataset.sharedProfile") == "\"yes\"" &&
                      await second.Core.ExecuteScriptAsync("document.body.dataset.sharedProfile") == "\"yes\"",
                      "Both player windows see the file browser's profile cookie.");
                first.PlaybackButton.PerformClick();
                await WaitAsync(async () => await PausedAsync(first) && !await PausedAsync(second) &&
                    first.PlaybackButton.Icon == ToolbarIcon.Play && second.PlaybackButton.Icon == ToolbarIcon.Pause);
                var pausedAt = await TimeAsync(first);
                var secondBefore = await TimeAsync(second);
                await Task.Delay(500);
                Check(Math.Abs(await TimeAsync(first) - pausedAt) < 0.05 &&
                      await TimeAsync(second) - secondBefore > 0.15,
                      "Pausing one video leaves the other playing.");
                Check(await first.CommandAsync("forward"), "First pane receives a seek.");
                await WaitAsync(async () => await TimeAsync(first) > pausedAt + 8);
                var id = await first.Core.ExecuteScriptAsync("document.body.dataset.documentId");

                first.MoveButton.PerformClick();
                await WaitAsync(() => Task.FromResult(first.Popout?.FormBorderStyle == FormBorderStyle.None));
                Check(id == await first.Core.ExecuteScriptAsync("document.body.dataset.documentId"),
                      "Moving to a borderless window preserves the loaded document.");
                first.MoveButton.PerformClick();
                await WaitAsync(() => Task.FromResult(first.Popout == null));
                Check(id == await first.Core.ExecuteScriptAsync("document.body.dataset.documentId") &&
                      await PausedAsync(first), "Docking preserves the paused video.");

                for (var i = 3; i <= 6; i++)
                {
                    var expected = i;
                    await file.Core.ExecuteScriptAsync($"document.getElementById('v{expected}').click()");
                    await WaitAsync(() => Task.FromResult(main.Players.Count == expected));
                }
                Check(await first.CommandAsync("play"), "First pane receives resume.");
                await WaitAsync(async () =>
                {
                    foreach (var pane in main.Players)
                        if (await PausedAsync(pane) || await TimeAsync(pane) <= 0.1)
                            return false;
                    return true;
                });
                var times = await Task.WhenAll(main.Players.Select(TimeAsync));
                await Task.Delay(450);
                var advanced = await Task.WhenAll(main.Players.Select(TimeAsync));
                Check(times.Zip(advanced).All(pair => Math.Abs(pair.First - pair.Second) > 0.1),
                      "All six playback clocks advance together.");
                var wall = first.Parent as TableLayoutPanel;
                Check(wall is { ColumnCount: 3, RowCount: 2 } &&
                      main.Players.All(pane => pane.Parent == wall), "Six videos form a 3 × 2 wall.");
                var previousSize = window.Size;
                window.Size = window.MinimumSize;
                var narrowControls = Control.FromHandle(first.ToolbarHandle)!.Controls
                    .OfType<FlowLayoutPanel>().Single();
                Check(narrowControls.Width <= first.ClientSize.Width,
                      "Player buttons fit the smallest supported six-tile wall.");
                window.Size = previousSize;
                Check(main.FormBorderStyle == FormBorderStyle.None &&
                      main.VideoWall.FormBorderStyle == FormBorderStyle.None,
                      "Normal browser and wall windows use custom borderless chrome.");
                var otherOrigin = new UriBuilder(fixture) { Host = "localhost", Path = "/external" }.Uri;
                var sourceBeforeAddress = file.Core.Source;
                var countBeforeAddress = main.TabCount;
                var addressBox = (TextBox)toolbar.Controls.Find("BrowserAddress", true).Single();
                Check(addressBox.ReadOnly, "The pinned 115 tab has a read-only address.");
                addressBox.Text = otherOrigin.AbsoluteUri;
                SendMessage(addressBox.Handle, 0x0100, new IntPtr((int)Keys.Enter), IntPtr.Zero);
                SendMessage(addressBox.Handle, 0x0101, new IntPtr((int)Keys.Enter), IntPtr.Zero);
                Check(main.TabCount == countBeforeAddress && file.Core.Source == sourceBeforeAddress,
                    "Enter cannot open an address from the pinned tab.");
                var blank = await main.OpenTabAsync("about:blank");
                Check(blank != null && !addressBox.ReadOnly, "Ordinary tabs have an editable address.");
                countBeforeAddress = main.TabCount;
                addressBox.Text = otherOrigin.AbsoluteUri;
                SendMessage(addressBox.Handle, 0x0100, new IntPtr((int)Keys.Enter), IntPtr.Zero);
                SendMessage(addressBox.Handle, 0x0101, new IntPtr((int)Keys.Enter), IntPtr.Zero);
                await WaitAsync(() => Task.FromResult(main.TabCount == countBeforeAddress + 1 &&
                    main.SelectedBrowser()?.View.CoreWebView2?.Source == otherOrigin.AbsoluteUri));
                var external = main.SelectedBrowser();
                Check(external != null && external != file && file.Core.Source == sourceBeforeAddress,
                    "Submitting the address bar opens a new tab and leaves the 115 tab unchanged.");
                await WaitAsync(async () => await external!.Core.ExecuteScriptAsync(
                    "Boolean(document.getElementById('magnet'))") == "true");
                main.BookmarkCurrentPage();
                var tabs = main.Controls.OfType<BrowserTabs>().Single();
                var tabStrip = tabs.Strip;
                var tabIndex = tabs.SelectedIndex;
                var tabRect = tabStrip.GetTabRect(tabIndex);
                var buttonPoint = (tabRect.Right - 15) | ((tabRect.Top + tabRect.Height / 2) << 16);
                var beforeClose = main.TabCount;
                SendMessage(tabStrip.Handle, 0x0201, new IntPtr(1), new IntPtr(buttonPoint));
                SendMessage(tabStrip.Handle, 0x0202, IntPtr.Zero, new IntPtr(buttonPoint));
                Check(main.TabCount == beforeClose - 1 && external!.IsDisposed,
                    "Clicking X closes the corresponding tab.");
                await main.ReopenClosedTabAsync();
                Check(main.TabCount == beforeClose && tabs.SelectedIndex == tabIndex,
                    "The recently closed page opens in the previous tab position.");
                external = main.SelectedBrowser();
                await WaitAsync(async () => await external!.Core.ExecuteScriptAsync(
                    "Boolean(document.getElementById('magnet'))") == "true");
                var star = icons.Single(icon => icon.Icon == ToolbarIcon.Starred);
                star.PerformClick();
                var bookmarksBar = (ToolStrip)main.Controls["BookmarksBar"]!;
                Check(bookmarksBar.Visible && bookmarksBar.Top == toolbar.Bottom &&
                      bookmarksBar.Bottom == tabs.Top &&
                      bookmarksBar.Items.Cast<ToolStripItem>().Any(item => item.Text == "管理收藏"),
                    "The star shows a horizontal Chinese bookmark bar between the address and tabs.");
                var savedItem = bookmarksBar.Items.OfType<ToolStripButton>()
                    .Single(item => item.ToolTipText == otherOrigin.AbsoluteUri);
                var countBeforeBookmark = main.TabCount;
                savedItem.PerformClick();
                star.PerformClick();
                Check(!bookmarksBar.Visible, "The star also hides the bookmark bar.");
                await WaitAsync(() => Task.FromResult(main.TabCount == countBeforeBookmark + 1 &&
                    main.SelectedBrowser()?.View.CoreWebView2?.Source == otherOrigin.AbsoluteUri));
                external = main.SelectedBrowser();
                await WaitAsync(async () => await external!.Core.ExecuteScriptAsync(
                    "Boolean(document.getElementById('magnet'))") == "true");
                var activePage = tabs.SelectedTab;
                var beforeCtrlClick = main.TabCount;
                var activeAddress = addressBox.Text;
                await external!.Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    "{\"type\":\"mousePressed\",\"x\":25,\"y\":140,\"button\":\"left\",\"clickCount\":1,\"modifiers\":2}");
                await external.Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    "{\"type\":\"mouseReleased\",\"x\":25,\"y\":140,\"button\":\"left\",\"clickCount\":1,\"modifiers\":2}");
                await WaitAsync(() => Task.FromResult(main.TabCount == beforeCtrlClick + 1 &&
                    (tabs.Pages[^1].Tag as BrowserPane)?.View.CoreWebView2?.Source.EndsWith("?q=background") == true));
                Check(tabs.SelectedTab == activePage && addressBox.Text == activeAddress && external.View.Visible,
                    "Ctrl-click loads in a background tab without changing the visible page.");
                var backgroundTab = tabs.Pages[^1];
                var previousIndex = tabs.IndexOf(activePage!);
                var start = tabStrip.GetTabRect(previousIndex);
                var destination = tabStrip.GetTabRect(tabs.IndexOf(backgroundTab));
                var y = start.Top + start.Height / 2;
                SendMessage(tabStrip.Handle, 0x0201, new IntPtr(1), new IntPtr((start.Left + 12) | (y << 16)));
                SendMessage(tabStrip.Handle, 0x0200, new IntPtr(1), new IntPtr((destination.Right - 32) | (y << 16)));
                SendMessage(tabStrip.Handle, 0x0202, IntPtr.Zero, new IntPtr((destination.Right - 32) | (y << 16)));
                Check(tabs.IndexOf(activePage!) == previousIndex + 1 && tabs.Pages[0].Tag == file &&
                      tabs.SelectedTab == activePage && main.SelectedBrowser() == external,
                    "Dragging reorders tabs while preserving the active WebView and the pinned 115 tab.");
                await WaitAsync(() => Task.FromResult(activePage!.Icon != null));
                var tabsPreview = Path.ChangeExtension(evidence, ".tabs.png");
                using (var preview = new Bitmap(tabStrip.Width, tabStrip.Height))
                {
                    tabStrip.DrawToBitmap(preview, tabStrip.ClientRectangle);
                    preview.Save(tabsPreview);
                }
                var tabCount = main.TabCount;
                var status = main.Controls.OfType<Label>().Single().Text;
                Check(!file.View.Visible, "The 115 pane starts out in the background.");
                async Task CheckMagnetAsync(int submissions, string message, Color expectedColor, Func<Task> trigger)
                {
                    await trigger();
                    await WaitAsync(async () => main.CloudBrowser?.View.CoreWebView2 != null &&
                        await main.CloudBrowser.Core.ExecuteScriptAsync(
                            $"document.body.dataset.submissions === '{submissions}'") == "true");
                    await WaitAsync(() => Task.FromResult(main.OwnedForms.OfType<CloudToastWindow>()
                        .Any(toast => toast.BackgroundImage is Bitmap bitmap &&
                            bitmap.GetPixel(bitmap.Width - 5, bitmap.Height - 5).ToArgb() == expectedColor.ToArgb())));
                    Check(await main.CloudBrowser!.Core.ExecuteScriptAsync(
                        $"document.querySelector('.ex-popoup-hint [rel=con]').textContent === '{message}'") == "true",
                        "The relayed notification contains the website result.");
                    Check(main.TabCount == tabCount && main.SelectedBrowser() == external &&
                          !main.ClientRectangle.IntersectsWith(main.CloudBrowser.Bounds) && file.Core.Source == sourceBeforeAddress &&
                          await file.Core.ExecuteScriptAsync("document.body.dataset.submissions") == "\"0\"" &&
                          main.Controls.OfType<Label>().Single().Text == status,
                        "Cloud download keeps the primary source, selected tab, tab count and status unchanged.");
                }
                var cleanupRules = new CleanupOptions(CleanupMode.Automatic, 20, true, ".srt,.ass");
                Check(main.SaveCleanupOptions(cleanupRules), "The cleanup test can enable a scoped automatic rule.");
                await CheckMagnetAsync(1, "成功添加云下载", Color.FromArgb(54, 183, 75), async () =>
                {
                    await external!.Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                        "{\"type\":\"mousePressed\",\"x\":25,\"y\":25,\"button\":\"left\",\"clickCount\":1}");
                    await external.Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                        "{\"type\":\"mouseReleased\",\"x\":25,\"y\":25,\"button\":\"left\",\"clickCount\":1}");
                });
                await CheckMagnetAsync(2, "任务已存在，请勿输入重复的链接地址", Color.FromArgb(253, 156, 7), () =>
                {
                    addressBox.Text = "magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567";
                    SendMessage(addressBox.Handle, 0x0100, new IntPtr((int)Keys.Enter), IntPtr.Zero);
                    SendMessage(addressBox.Handle, 0x0101, new IntPtr((int)Keys.Enter), IntPtr.Zero);
                    return Task.CompletedTask;
                });
                var worker = main.CloudBrowser;
                await CheckMagnetAsync(3, "成功添加云下载", Color.FromArgb(54, 183, 75), async () =>
                {
                    await external!.Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                        "{\"type\":\"mousePressed\",\"x\":25,\"y\":80,\"button\":\"left\",\"clickCount\":1}");
                    await external.Core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                        "{\"type\":\"mouseReleased\",\"x\":25,\"y\":80,\"button\":\"left\",\"clickCount\":1}");
                });
                await Task.Delay(1100);
                await CheckMagnetAsync(4, "任务已存在，请勿输入重复的链接地址", Color.FromArgb(253, 156, 7), () =>
                {
                    addressBox.Text = "ed2k://|file|sample.bin|42|0123456789abcdef0123456789abcdef|/";
                    SendMessage(addressBox.Handle, 0x0100, new IntPtr((int)Keys.Enter), IntPtr.Zero);
                    SendMessage(addressBox.Handle, 0x0101, new IntPtr((int)Keys.Enter), IntPtr.Zero);
                    return Task.CompletedTask;
                });
                Check(main.CloudBrowser == worker && await worker!.Core.ExecuteScriptAsync("Boolean(document.body.dataset.clickedTooEarly)") == "false",
                    "Cloud download never clicks Start before the 115 plugin is ready.");
                var logFile = Directory.GetFiles(log.DirectoryPath!, "*.jsonl").Single();
                using (var reader = new StreamReader(File.Open(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
                {
                    var magnetLog = reader.ReadToEnd().Split('\n')
                        .Where(line => line.Contains("\"name\":\"cloud_download_result\"")).ToArray();
                    Check(magnetLog.Length == 4 && magnetLog.All(line => line.Contains("\"HttpStatus\":200")),
                        "Both magnet actions reach the Cloud Download endpoint.");
                }
                using (var fixtureClient = new HttpClient())
                {
                    await WaitAsync(async () =>
                        await fixtureClient.GetStringAsync(new Uri(fixture, "/fixture-recycled")) == "[\"302\", \"303\"]");
                    var oldFolder = await fixtureClient.GetStringAsync(new Uri(fixture, "/files?cid=201"));
                    var newFolder = await fixtureClient.GetStringAsync(new Uri(fixture, "/files?cid=202"));
                    Check(oldFolder.Contains("Old file.txt") && newFolder.Contains("Feature.mp4") &&
                          newFolder.Contains("Subtitle.srt") && !newFolder.Contains("Ad.mp4") && !newFolder.Contains("Link.html"),
                        "Instant transfer cleans only eligible files in the new task folder.");
                    Check(main.SaveCleanupOptions(cleanupRules with { Mode = CleanupMode.Ask }),
                        "Cleanup can switch to explicit review.");
                    addressBox.Text = "magnet:?xt=urn:btih:1123456789abcdef0123456789abcdef01234567";
                    SendMessage(addressBox.Handle, 0x0100, new IntPtr((int)Keys.Enter), IntPtr.Zero);
                    SendMessage(addressBox.Handle, 0x0101, new IntPtr((int)Keys.Enter), IntPtr.Zero);
                    await WaitAsync(() => Task.FromResult(Application.OpenForms.Cast<Form>()
                        .Any(form => form.Text == "云下载文件清理" && form.Visible)));
                    var review = Application.OpenForms.Cast<Form>().Single(form => form.Text == "云下载文件清理");
                    var candidates = review.Controls.OfType<ListView>().Single();
                    Check(candidates.Items.Count == 1 && candidates.Items[0].Text == "Second ad.mp4",
                        "A new stable folder can be reviewed without a separate completed status.");
                    review.DialogResult = DialogResult.Cancel;
                    Check((await fixtureClient.GetStringAsync(new Uri(fixture, "/files?cid=204"))).Contains("Second ad.mp4"),
                        "Skipping the review does not recycle its candidate.");
                }
                Check(main.SaveCleanupOptions(CleanupOptions.Default), "Cleanup can be turned off.");
                var demo = new LoginDetails("wall-qa", "fixture-only");
                var testVault = new WindowsLoginStore("115VideoWall/test/" + Guid.NewGuid().ToString("N"));
                try
                {
                    testVault.Save(demo);
                    var restored = testVault.Load();
                    Check(restored?.Account == demo.Account && restored.Password == demo.Password,
                        "The Windows vault saves and reloads an isolated fixture entry.");
                }
                finally
                {
                    testVault.Forget();
                }
                Check(testVault.Load() == null, "The test vault entry was removed.");

                var accountTab = await main.OpenTabAsync(new Uri(fixture, "/account-login").AbsoluteUri);
                Check(accountTab != null, "The account login fixture opened.");
                await WaitAsync(async () => await accountTab!.Core.ExecuteScriptAsync(
                    "Boolean(document.getElementById('js-login_form'))") == "true");
                var login = await LoginAutomation.TryAsync(accountTab!, new SitePolicy(fixture), demo);
                Check(login == LoginOutcome.NeedsVerification &&
                      await accountTab!.Core.ExecuteScriptAsync(
                          "document.body.dataset.valid === 'true' && document.body.dataset.submits === '1'") == "true",
                    "Auto sign-in selects the agreement, submits once and stops at verification.");

                var challengeTab = await main.OpenTabAsync(new Uri(fixture, "/verify-first").AbsoluteUri);
                Check(challengeTab != null, "The existing verification fixture opened.");
                await WaitAsync(async () => await challengeTab!.Core.ExecuteScriptAsync(
                    "Boolean(document.getElementById('js-mvcode'))") == "true");
                var challenge = await LoginAutomation.TryAsync(challengeTab!, new SitePolicy(fixture), demo);
                Check(challenge == LoginOutcome.NeedsVerification &&
                      await challengeTab!.Core.ExecuteScriptAsync(
                          "document.body.dataset.submits === '0' && !document.getElementById('js-passwd').value") == "true",
                      "Existing verification prevents credential entry or submission.");
                Check(await LoginAutomation.TryAsync(external, new SitePolicy(fixture), demo) == LoginOutcome.Unavailable,
                    "An unrelated origin is ineligible for auto sign-in.");
                var redirect = new UriBuilder(fixture) { Host = "localhost", Path = "/login-redirect" }.Uri;
                external.Core.Navigate(redirect.AbsoluteUri);
                await WaitAsync(async () => await external.Core.ExecuteScriptAsync(
                    "Boolean(document.getElementById('login-complete'))") == "true");
                Check(new Uri(external.Core.Source).Host == fixture.Host,
                    "Browser allows the cross-origin post-login navigation.");
                var historyUri = new Uri(fixture, "/query-page?q=search");
                var tracked = await main.OpenTabAsync(historyUri.AbsoluteUri);
                Check(tracked != null, "History fixture opened.");
                await WaitAsync(async () => await tracked!.Core.ExecuteScriptAsync(
                    "Boolean(document.getElementById('history-fixture'))") == "true");
                main.CloseBrowserTab(tracked!);
                var historyPreview = Path.ChangeExtension(evidence, ".history.png");
                icons.Single(icon => icon.Icon == ToolbarIcon.History).PerformClick();
                {
                    var history = Application.OpenForms.OfType<BrowserLibraryWindow>().Single();
                    var search = (TextBox)history.Controls.Find("LibrarySearch", true).Single();
                    var table = (DataGridView)history.Controls.Find("LibraryPages", true).Single();
                    Check(history.Text == "浏览历史" && table.Columns[2].HeaderText == "访问时间" &&
                          !table.EnableHeadersVisualStyles, "History uses the redesigned dark Chinese interface.");
                    search.Text = "q=search";
                    Check(table.Rows.Count == 1, "History searches the complete address.");
                    using var preview = new Bitmap(history.Width, history.Height);
                    history.DrawToBitmap(preview, history.ClientRectangle);
                    preview.Save(historyPreview);
                    search.Text = "no-match-fixture";
                    Check(table.Rows.Count == 0, "History handles no results.");
                    history.Close();
                }
                var revisedBookmark = new UriBuilder(otherOrigin) { Path = "/query-page", Query = "q=bookmarked" }
                    .Uri.AbsoluteUri;
                var bookmarksPreview = Path.ChangeExtension(evidence, ".bookmarks.png");
                icons.Single(icon => icon.Icon is ToolbarIcon.Star or ToolbarIcon.Starred).PerformClick();
                main.BeginInvoke((MethodInvoker)(() =>
                {
                    var library = Application.OpenForms.OfType<BrowserLibraryWindow>().Single();
                    var grid = (DataGridView)library.Controls.Find("LibraryPages", true).Single();
                    var original = (BrowserPage)grid.Rows[0].Tag!;
                    grid.Rows[0].Selected = true;
                    var edit = library.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<Button>()
                        .Single(button => button.Text == "编辑收藏");
                    library.BeginInvoke((MethodInvoker)(() =>
                    {
                        var editor = Application.OpenForms.OfType<BookmarkEditor>().Single();
                        var title = (TextBox)editor.Controls.Find("BookmarkTitle", true).Single();
                        var address = (TextBox)editor.Controls.Find("BookmarkAddress", true).Single();
                        var save = editor.AcceptButton as Button ?? throw new InvalidOperationException("Missing save button.");
                        title.Text = "测试收藏";
                        address.Text = "javascript:alert(1)";
                        save.PerformClick();
                        Check(editor.DialogResult != DialogResult.OK, "A non-web bookmark address is rejected.");
                        address.Text = revisedBookmark;
                        save.PerformClick();
                    }));
                    edit.PerformClick();
                    Check(grid.Rows.Count == 1 && grid.Rows[0].Tag is BrowserPage edited &&
                          edited.Title == "测试收藏" && edited.Address == revisedBookmark && edited.Time == original.Time,
                        "Saving updates the bookmark title and URL without changing its original timestamp.");
                    using var preview = new Bitmap(library.Width, library.Height);
                    library.DrawToBitmap(preview, library.ClientRectangle);
                    preview.Save(bookmarksPreview);
                    library.Close();
                }));
                bookmarksBar.Items.OfType<ToolStripButton>().Single(item => item.Text == "管理收藏").PerformClick();
                Check(bookmarksBar.Items.OfType<ToolStripButton>()
                    .Any(item => item.Text == "测试收藏" && item.ToolTipText == revisedBookmark),
                    "The bookmark bar updates when an edited bookmark is saved.");
                Check(!BrowserDataStore.CanRemember("https://example.test/callback?auth_token=fixture")
                      && !BrowserDataStore.CanRemember("https://example.test/#/auth?access_token=fixture"),
                    "Temporary credential links do not enter browser history.");
                await second.Core.ExecuteScriptAsync("window.wallMoveMarker = 'retained'");
                var screen = Screen.FromControl(window).Bounds;
                var outside = new Point(screen.Left - 30, screen.Top + screen.Height / 2);
                var release = second.PointToClient(outside);
                SendMessage(second.DragTitle.Handle, 0x0201, new IntPtr(1), new IntPtr(10 | (10 << 16)));
                SendMessage(second.Handle, 0x0202, IntPtr.Zero,
                    new IntPtr((release.X & 0xFFFF) | ((release.Y & 0xFFFF) << 16)));
                var otherWall = (WallWindow)second.FindForm()!;
                Check(otherWall != window && otherWall.Players.SequenceEqual(new[] { second }),
                    "Dropping outside creates another wall with the same video.");
                await file.Core.ExecuteScriptAsync("window.open('/watch/7', '_blank')");
                await WaitAsync(() => Task.FromResult(main.Players.Count == 7 && otherWall.Players.Count == 2));
                var seventh = main.Players[^1];
                main.MoveVideoToWall(seventh, null, otherWall.Location);
                var thirdWall = (WallWindow)seventh.FindForm()!;
                thirdWall.Bounds = otherWall.Bounds;
                var mergePoint = seventh.PointToClient(new Point(otherWall.Left + 90, otherWall.Top + 18));
                SendMessage(seventh.DragTitle.Handle, 0x0201, new IntPtr(1), new IntPtr(10 | (10 << 16)));
                SendMessage(seventh.Handle, 0x0202, IntPtr.Zero,
                    new IntPtr((mergePoint.X & 0xFFFF) | ((mergePoint.Y & 0xFFFF) << 16)));
                Check(thirdWall.IsDisposed && otherWall.Players.Contains(seventh),
                    "Dragging from an overlapping detached wall merges the video into the other wall.");
                main.MoveVideoToWall(second, window, window.Location);
                Check(window.Players.Contains(second) && !otherWall.Players.Contains(second) &&
                      await second.Core.ExecuteScriptAsync("window.wallMoveMarker") == "\"retained\"",
                    "New videos prefer the destination wall and a transfer keeps the loaded video document.");
                var customGrid = new WallGridSettings(false, 1, 2);
                var settingsPreview = Path.ChangeExtension(evidence, ".settings.png");
                main.BeginInvoke((MethodInvoker)(() =>
                {
                    var settings = Application.OpenForms.Cast<Form>().Single(form => form.Text == "设置");
                    var nav = settings.Controls.OfType<FlowLayoutPanel>().Single();
                    var details = (Panel)settings.Controls["SettingsContent"]!;
                    nav.Controls.OfType<Button>().Single(button => button.Text == "关于").PerformClick();
                    Check(details.Controls.Cast<Panel>().Single(page => page.Visible).Controls.OfType<FlowLayoutPanel>().Single()
                        .Controls.OfType<Label>().Any(label => label.Text.Contains(Branding.Version) && label.Text.Contains("2026-11-22")),
                        "About displays the release version.");
                    using (var preview = new Bitmap(settings.Width, settings.Height))
                    {
                        settings.DrawToBitmap(preview, new Rectangle(Point.Empty, settings.Size));
                        preview.Save(settingsPreview);
                    }
                    nav.Controls.OfType<Button>().Single(button => button.Text == "视频墙").PerformClick();
                    var options = details.Controls.Cast<Panel>().Single(page => page.Visible).Controls.OfType<TableLayoutPanel>().Single();
                    options.Controls.OfType<CheckBox>().Single(check => check.Text == "横屏自动排列").Checked = false;
                    var numbers = options.Controls.OfType<NumericUpDown>().ToArray();
                    numbers[0].Value = customGrid.Columns;
                    numbers[1].Value = customGrid.Rows;
                    options.Controls.OfType<FlowLayoutPanel>().SelectMany(panel => panel.Controls.OfType<Button>())
                        .Single(button => button.Text == "保存").PerformClick();
                }));
                icons.Single(icon => icon.Icon == ToolbarIcon.Settings).PerformClick();
                Check(main.Players.Count == 7 &&
                      main.Players.All(video => video.FindForm() is WallWindow w && w.Players.Count <= 2 &&
                          w.Grid.ColumnCount == 1 && w.Grid.RowCount == 2) &&
                      new LocalJsonFile<WallGridSettings>(scratch, "wall-grid", log).Read() is
                          { Automatic: false, Columns: 1, Rows: 2 },
                    "A smaller saved grid redistributes all playing videos.");
                Check(main.SaveWallGrid(new WallGridSettings(true, 3, 2)), "The automatic layout can be restored.");
                var boss = new BossShortcut(true, Keys.Control | Keys.Alt | Keys.Shift | Keys.F9);
                Check(RegisterHotKey(main.Handle, 777, 7, (uint)Keys.F9), "The test reserves a shortcut.");
                try
                {
                    Check(main.SaveBossShortcut(boss)?.Contains("已被占用") == true,
                        "Shortcut registration reports an actual Windows conflict.");
                }
                finally
                {
                    UnregisterHotKey(main.Handle, 777);
                }
                Check(main.SaveBossShortcut(boss) == null, "An available custom shortcut registers.");
                await first.CommandAsync("play");
                SendMessage(main.Handle, 0x0312, new IntPtr(1), IntPtr.Zero);
                await WaitAsync(async () => !main.Visible && !window.Visible && first.Core.IsMuted &&
                    await first.Core.ExecuteScriptAsync("document.querySelector('video').paused") == "true");
                SendMessage(main.Handle, 0x0312, new IntPtr(1), IntPtr.Zero);
                await WaitAsync(() => Task.FromResult(main.Visible && window.Visible));
                Check(await first.Core.ExecuteScriptAsync("document.querySelector('video').paused") == "true" &&
                      main.SaveBossShortcut(boss with { Enabled = false }) == null,
                    "Restoring from the shortcut leaves the video paused.");
                var closingWall = (WallWindow)seventh.FindForm()!;
                Check(closingWall != window, "The wall-close fixture has its own window.");
                closingWall.Close();
                await WaitAsync(() => Task.FromResult(seventh.IsDisposed));
                Check(!first.IsDisposed && main.Players.Contains(first),
                    "Closing a wall disposes its own playback WebView and leaves another wall intact.");
                if (!second.IsDisposed)
                {
                    var closeVideo = second.Controls.OfType<Panel>().Single().Controls.OfType<FlowLayoutPanel>().Single()
                        .Controls.OfType<ToolbarIconButton>().Single(button => button.Icon == ToolbarIcon.CloseTab);
                    closeVideo.PerformClick();
                    Check(second.IsDisposed && !first.IsDisposed, "Closing one tile ends only that playback page.");
                }
                main.Bounds = LayoutFixtureBounds(915, 640, 30, 36);
                window.Bounds = LayoutFixtureBounds(865, 570, 80, 74);
                first.MoveButton.PerformClick();
                await WaitAsync(() => Task.FromResult(first.Popout != null));
                first.Popout!.Bounds = LayoutFixtureBounds(520, 310, 120, 108);
                var layout = Path.Combine(scratch, "window-layout.json");
                await WaitAsync(() => Task.FromResult(new WindowLayoutStore(scratch, log).Get("player-1")?.Rectangle ==
                    LayoutFixtureBounds(520, 310, 120, 108)));
                window.SetFullscreen(true);
                main.MaximizeOnCurrentScreen();
                main.WindowState = FormWindowState.Minimized;
                var oldScreen = new Rectangle(-1600, 0, 1600, 900);
                var newScreen = new Rectangle(0, 0, 1280, 720);
                var oldWindow = new Rectangle(-1500, 90, 850, 620);
                Check(WindowPlacement.FitOnScreens(oldWindow, [oldScreen, newScreen], newScreen) == oldWindow &&
                      newScreen.Contains(WindowPlacement.FitOnScreens(oldWindow, [newScreen], newScreen)),
                      "Preserve a window on a connected monitor and recover it after disconnect.");
                File.WriteAllText(evidence, JsonSerializer.Serialize(new
                {
                    passed = true, players = main.Players.Count, independentPause = true,
                    seek = true, borderlessPopout = true, preservedDocument = true,
                    sharedProfile = true, concurrentPlayback = true, grid = "3x2",
                    websiteFullscreen = true, independentWall = true, immersiveWall = true, hoverToolbar = true, logDirectory = log.DirectoryPath, profileData = scratch,
                    borderlessBrowser = true, thirdPartyTabs = true, addressOpensNewTab = true, pinnedAddressReadOnly = true,
                    backgroundMagnet = true, magnetFromAddress = true, waitsForCloudAuthorization = true,
                    nativeSuccessAndDuplicate = true, backgroundCloudBrowser = true, ed2k = true,
                    wallTransfer = true, preferredWallRouting = true, loginRedirect = true, closeTabWithX = true, bookmarksBar = true,
                    backgroundCtrlClick = true, dragTabReorder = true, tabsPreview, historyPreview, bookmarksPreview,
                    customWallGrid = true, overlappingWallDrop = true,
                    settingsNavigation = true, settingsPreview, bossShortcutAndConflict = true, wallClosesPlayback = true,
                    compactToolbar = true, toolbarPreview,
                    credentialVault = true, autoSignInStopsForVerification = true,
                    promoClosed = true, localPlaybackToggle = true, groupButtons = true, playerToolbarPreview,
                }));
                exitCode = 0;
            }
            catch (Exception ex)
            {
                File.WriteAllText(evidence, JsonSerializer.Serialize(new
                {
                    passed = false, error = ex.ToString(), logDirectory = log.DirectoryPath,
                }));
            }
            finally
            {
                main.Close();
            }
        };
        Application.Run(main);
        return exitCode;
    }

    internal static int VerifyRestart(Uri fixture, string profileData, string evidence)
    {
        var passed = false;
        var vault = new WindowsLoginStore("115VideoWall/test/" + Guid.NewGuid().ToString("N"));
        vault.Save(new LoginDetails("wall-qa", "fixture-only"));
        using var log = new RunLog(profileData);
        using var main = new MainForm(profileData, log, new SitePolicy(new Uri(fixture, "/account-login")), vault);
        main.Shown += async (_, _) =>
        {
            try
            {
                await WaitAsync(async () => main.FileBrowser?.View.CoreWebView2 != null &&
                    await main.FileBrowser!.Core.ExecuteScriptAsync(
                        "document.body.dataset.valid === 'true' && document.body.dataset.submits === '1'") == "true");
                Check(await main.RestoreLastPlaybackAsync() == 0 && main.Players.Count == 0,
                    "The previous video pages remain closed until the 115 session is authenticated.");
                var saved = new LocalJsonFile<LastPlayback>(profileData, "last-playback", log).Read();
                Check(saved is { Addresses.Length: > 1 },
                    "The previous process saved the active player pages.");
                var expectedHistory = new Uri(fixture, "/query-page?q=search").AbsoluteUri;
                var expectedBookmark = new UriBuilder(fixture)
                    { Host = "localhost", Path = "/query-page", Query = "q=bookmarked" }.Uri.AbsoluteUri;
                using (var browserData = new BrowserDataStore(profileData, log))
                {
                    Check(browserData.Bookmarks.Any(page => page.Address == expectedBookmark && page.Title == "测试收藏") &&
                          browserData.History.Any(page => page.Address == expectedHistory) &&
                          browserData.LastClosed?.Page.Address == expectedHistory,
                          "Bookmarks, visit history, and recently closed tabs persist across restart.");
                }
                await main.ReopenClosedTabAsync();
                await WaitAsync(() => Task.FromResult(main.SelectedBrowser()?.View.CoreWebView2?.Source == expectedHistory));
                Check(main.WindowState == FormWindowState.Maximized &&
                      main.RestoreBounds == LayoutFixtureBounds(915, 640, 30, 36),
                      "The browser opens maximized with its previous normal bounds even if closed minimized.");
                var video = await main.OpenTabAsync(new Uri(fixture, "/watch/1").AbsoluteUri);
                Check(video != null, "The test player reopened.");
                await WaitAsync(() => Task.FromResult(main.VideoWall.Fullscreen && main.Players.Count == 1));
                Check(main.VideoWall.CapturePlacement().Rectangle == LayoutFixtureBounds(865, 570, 80, 74),
                      "The wall restores fullscreen and its previous normal bounds.");
                main.VideoWall.SetFullscreen(false);
                Check(main.VideoWall.Bounds == LayoutFixtureBounds(865, 570, 80, 74),
                      "The restored wall returns to its saved normal size and position.");
                var player = main.Players[0];
                player.MoveButton.PerformClick();
                await WaitAsync(() => Task.FromResult(player.Popout != null));
                Check(player.Popout!.Bounds == LayoutFixtureBounds(520, 310, 120, 108),
                      "The detached player restores its saved position and size.");
                var browser = await main.OpenTabAsync(new Uri(fixture, "/verify-login").AbsoluteUri);
                if (browser == null)
                    throw new InvalidOperationException("The verification tab did not open.");
                await WaitAsync(async () => await browser.Core.ExecuteScriptAsync(
                    "Boolean(document.getElementById('session-persisted'))") == "true");
                var sessionCookie = await browser.Core.ExecuteScriptAsync(
                    "document.getElementById('session-persisted')?.dataset.session") == "\"true\"";
                main.FileBrowser!.Core.Navigate(fixture.AbsoluteUri);
                await WaitAsync(async () => await main.FileBrowser.Core.ExecuteScriptAsync("window.USER_ID === 418") == "true");
                var expectedRestores = saved!.Addresses.Count(address => address != player.Core.Source);
                Check(await main.RestoreLastPlaybackAsync() == expectedRestores,
                    "Reopening a session skips already open videos and opens the rest.");
                await WaitAsync(() => Task.FromResult(main.Players.Count == saved.Addresses.Length &&
                    main.Players.All(pane => pane.View.CoreWebView2 != null && pane.Core.Source.StartsWith(fixture.AbsoluteUri))));
                Check(await main.RestoreLastPlaybackAsync() == 0, "Reopening again creates no duplicates.");
                passed = true;
                File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed, persistentCookie = true, sessionCookie,
                    autoSignInOnStartup = true, windowPlacementRestored = true, browserLibraryRestored = true,
                    lastPlaybackRestored = true }));
            }
            catch (Exception ex)
            {
                File.WriteAllText(evidence, JsonSerializer.Serialize(new { passed, error = ex.ToString() }));
            }
            finally
            {
                main.Close();
            }
        };
        try
        {
            Application.Run(main);
            return passed ? 0 : 1;
        }
        finally
        {
            vault.Forget();
        }
    }

    internal static int CheckLanding(string evidence)
    {
        var scratch = Path.Combine(Path.GetTempPath(), "115VideoWall-tests", Guid.NewGuid().ToString("N"));
        var passed = false;
        using var log = new RunLog(scratch);
        using var main = new MainForm(scratch, log);
        main.Shown += async (_, _) =>
        {
            try
            {
                await WaitAsync(async () =>
                {
                    if (main.FileBrowser?.View.CoreWebView2 == null ||
                        !Uri.TryCreate(main.FileBrowser.Core.Source, UriKind.Absolute, out var address) ||
                        address.Scheme != Uri.UriSchemeHttps || !new SitePolicy().Is115Page(address.AbsoluteUri))
                        return false;
                    return await main.FileBrowser.Core.ExecuteScriptAsync(
                        "Boolean(document.body && document.body.innerText.trim().length > 10)") == "true";
                });
                var pane = main.FileBrowser!;
                var page = new Uri(pane.Core.Source);
                await Task.Delay(1500);
                var ui = await pane.Core.ExecuteScriptAsync("""
                    (() => {
                      const visible = node => Boolean(node?.getClientRects().length);
                      return {
                        formExists: Boolean(document.querySelector('#js-login_form #js-account')),
                        formVisible: visible(document.querySelector('#js-login_form')),
                        accountMethodVisible: visible(document.querySelector('a[lgb-nav="login"]')),
                        publicLoginEntries: [...document.querySelectorAll('a,button,span')]
                          .filter(n => visible(n) && n.children.length === 0 && n.textContent.trim() === '登录')
                          .slice(0, 4).map(n => ({ id: n.id, className: String(n.className), rel: n.getAttribute('rel') }))
                      };
                    })()
                    """);
                await pane.Core.ExecuteScriptAsync("""
                    (() => {
                      const method = document.querySelector('a[lgb-nav="login"]');
                      if (method?.getClientRects().length) method.click();
                    })()
                    """);
                var officialForm = await pane.Core.ExecuteScriptAsync("""
                    Boolean(document.querySelector('#js-login_form #js-passwd')?.getClientRects().length &&
                      document.querySelector('[rel="login_agreement"] [role="checkbox"]')?.getClientRects().length)
                    """) == "true";
                File.WriteAllText(evidence, JsonSerializer.Serialize(new {
                    passed = true, officialHost = page.IdnHost, logDirectory = log.DirectoryPath,
                    loginUi = JsonSerializer.Deserialize<JsonElement>(ui), officialForm,
                }));
                passed = true;
            }
            catch (Exception ex)
            {
                File.WriteAllText(evidence, JsonSerializer.Serialize(new {
                    passed = false, error = ex.ToString(), logDirectory = log.DirectoryPath,
                }));
            }
            finally
            {
                main.Close();
            }
        };
        Application.Run(main);
        return passed ? 0 : 1;
    }

    private static Rectangle LayoutFixtureBounds(int width, int height, int x, int y)
    {
        var area = Screen.PrimaryScreen!.WorkingArea;
        return new Rectangle(area.X + x, area.Y + y, width, height);
    }

    private static async Task<double> TimeAsync(BrowserPane pane)
    {
        if (pane.View.CoreWebView2 == null)
            return 0;
        var time = await pane.Core.ExecuteScriptAsync("document.querySelector('video')?.currentTime || 0");
        return JsonSerializer.Deserialize<double>(time);
    }

    private static async Task<bool> PausedAsync(BrowserPane pane) =>
        await pane.Core.ExecuteScriptAsync("Boolean(document.querySelector('video')?.paused)") == "true";

    private static async Task WaitAsync(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        while (!await condition())
            await Task.Delay(80, timeout.Token);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr window, int msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr window, int id);

    [DllImport("user32.dll")]
    private static extern IntPtr ChildWindowFromPointEx(IntPtr parent, Point point, uint flags);

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new InvalidOperationException(message);
    }
}
#endif
