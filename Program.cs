namespace VideoWall115;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);

#if DEBUG
        if (args.Length == 2 && args[0] == "--smoke-maximize")
            return SmokeTest.VerifyWallMaximize(args[1]);
        if (args.Length == 3 && args[0] == "--smoke")
            return SmokeTest.Run(new Uri(args[1]), args[2]);
        if (args.Length == 3 && args[0] == "--smoke-resume")
            return SmokeTest.VerifyPlaybackResume(new Uri(args[1]), args[2]);
        if (args.Length == 3 && args[0] == "--smoke-browser-tabs")
            return SmokeTest.VerifyBrowserTabSession(new Uri(args[1]), args[2]);
        if (args.Length == 3 && args[0] == "--smoke-history")
            return SmokeTest.VerifyHistoryWindow(new Uri(args[1]), args[2]);
        if (args.Length == 3 && args[0] == "--smoke-cleanup")
            return SmokeTest.VerifyCloudCleanup(new Uri(args[1]), args[2]);
        if (args.Length == 3 && args[0] == "--smoke-displays")
            return SmokeTest.VerifyWallDisplays(new Uri(args[1]), args[2]);
        if (args.Length == 2 && args[0] == "--smoke-overlay")
            return SmokeTest.VerifyOverlay(args[1]);
        if (args.Length == 2 && args[0] == "--smoke-window-moves")
            return SmokeTest.VerifyWindowMoves(args[1]);
        if (args.Length == 2 && args[0] == "--smoke-mute")
            return SmokeTest.VerifyMuteSettings(args[1]);
        if (args.Length == 4 && args[0] == "--smoke-restart")
            return SmokeTest.VerifyRestart(new Uri(args[1]), args[2], args[3]);
        if (args.Length == 2 && args[0] == "--probe-official")
            return SmokeTest.CheckLanding(args[1]);
#endif
        var data = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "115VideoWall");
        using var log = new RunLog(data);
        Application.ThreadException += (_, e) =>
        {
            log.Write("ui_error", new { errorType = e.Exception.GetType().Name });
            MessageBox.Show("操作失败。可查看本地日志，或重新打开程序。",
                "115 视频墙", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        };
        using var main = new MainForm(data, log, loginStore: new WindowsLoginStore());
        Application.Run(main);
        return 0;
    }
}
