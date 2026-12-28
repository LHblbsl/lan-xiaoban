using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using SideDock.Whiteboard.Standalone.Cloud;
using Application = System.Windows.Application;
using MessageBox = System.Windows.MessageBox;

namespace SideDock.Whiteboard.Standalone;

public partial class App : Application
{
    public static bool IsPortable { get; } = File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag"));
    public static string DataRoot { get; } = IsPortable
        ? Path.Combine(AppContext.BaseDirectory, "Data")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDockWhiteboard");
    public static bool SkippedGuide { get; private set; }
    readonly List<Window> _suspended = new();
    Mutex? _mutex;
    EventWaitHandle? _openEvent;
    TrayManager? _tray;

    static App()
    {
        // 必须早于任何 SideDock 类型读取 JsonStore / WebEnv / CloudPaths。
        Environment.SetEnvironmentVariable("SIDEBOARD_DATA_DIR", DataRoot);
        Environment.SetEnvironmentVariable("SIDEBOARD_STANDALONE", "1");
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        AppDomain.CurrentDomain.UnhandledException += (_, a) => Log("Unhandled: " + a.ExceptionObject);
        DispatcherUnhandledException += (_, a) => { Log("Dispatcher: " + a.Exception); a.Handled = true; };
        string? lanPath = GetLanArgument(e.Args);

        if (e.Args.Any(x => x.Equals("--after-reset", StringComparison.OrdinalIgnoreCase)))
        {
            Thread.Sleep(900);
            ResetDataDirectory();
        }
        if (e.Args.Any(x => x.Equals("--uninstall", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                foreach (var p in Process.GetProcessesByName("SideDockWhiteboard"))
                    if (p.Id != Environment.ProcessId) { try { p.Kill(); } catch { } }
                var r = MessageBox.Show(
                    "确定卸载蓝小板独立白板？\n\n「是」：卸载程序，并删除本机白板作品、设置和云端身份。\n「否」：只卸载程序，把白板作品留在本机。\n「取消」：暂不卸载。",
                    "卸载独立白板", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
                if (r == MessageBoxResult.Cancel) { Shutdown(0); return; }
                if (!Uninstaller.Start(r == MessageBoxResult.Yes))
                    MessageBox.Show("没有拿到管理员权限，未能启动卸载。\n请重新运行卸载并在系统弹窗中选择「是」。",
                        "蓝小板独立白板", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            catch (Exception ex) { Log("卸载失败: " + ex); }
            Shutdown(0);
            return;
        }

        bool first;
        _mutex = new Mutex(true, @"Local\SideDockWhiteboard.Standalone.v1", out first);
        if (!first)
        {
            if (lanPath != null)
            {
                try { Directory.CreateDirectory(DataRoot); File.WriteAllText(Path.Combine(DataRoot, "pending-lan.txt"), Path.GetFullPath(lanPath)); } catch { }
            }
            try { EventWaitHandle.OpenExisting(@"Local\SideDockWhiteboard.OpenBoard.v1").Set(); } catch { }
            Shutdown(0);
            return;
        }
        _openEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\SideDockWhiteboard.OpenBoard.v1");
        new Thread(() =>
        {
            while (true)
            {
                try { _openEvent.WaitOne(); Dispatcher.BeginInvoke(new Action(HandleWake)); } catch { break; }
            }
        }) { IsBackground = true, Name = "WhiteboardWake" }.Start();

        Directory.CreateDirectory(DataRoot);
        bool welcome = false, welcomeAuto = true, welcomeSkip = false, welcomeLan = true;
        string welcomeMarker = Path.Combine(DataRoot, ".portable-welcome");
        if (IsPortable && !File.Exists(welcomeMarker))
        {
            var ww = new PortableWelcomeWindow();
            if (ww.ShowDialog() != true) { Shutdown(0); return; }
            welcome = true; welcomeAuto = ww.AutoStartChosen; welcomeSkip = ww.SkipGuideChosen; welcomeLan = ww.AssociateLanChosen;
            try { File.WriteAllText(welcomeMarker, DateTime.Now.ToString("o")); } catch { }
        }
        AppSettings.Load();
        if (welcome) AppSettings.SetStartWithWindows(welcomeAuto);
        if (welcome && welcomeLan) LanAssociation.Register();
        var startupArg = e.Args.FirstOrDefault(x => x.StartsWith("--set-startup=", StringComparison.OrdinalIgnoreCase));
        if (startupArg != null)
            AppSettings.SetStartWithWindows(startupArg.EndsWith("=1", StringComparison.Ordinal));
        try
        {
            string prefFile = Path.Combine(DataRoot, "install-startup-pref.txt");
            if (File.Exists(prefFile))
            {
                string pref = File.ReadAllText(prefFile).Trim();
                if (pref == "0" || pref == "1") AppSettings.SetStartWithWindows(pref == "1");
                File.Delete(prefFile);
            }
        }
        catch { }
        try { AppSettings.SyncStartWithWindows(); } catch { }
        ForceStandaloneDefaults();
        // 白板退出的确认框来自主程序 AppDialog，它使用全局画刷；独立宿主必须自己填充这些资源。
        try { SideDock.UiTheme.Apply(false); } catch (Exception ex) { Log("UiTheme: " + ex.Message); }
        SkippedGuide = welcomeSkip || e.Args.Any(x => x.Equals("--skip-guide", StringComparison.OrdinalIgnoreCase));
        Environment.SetEnvironmentVariable("SIDEBOARD_SKIP_GUIDE", SkippedGuide ? "1" : null);

        _tray = new TrayManager();
        StandaloneModuleHost.Initialize();
        StandaloneCloud.Start();

        bool settingsOnly = e.Args.Any(x => x.Equals("--settings", StringComparison.OrdinalIgnoreCase));
        if (settingsOnly) Dispatcher.BeginInvoke(ShowSettings);
        else if (lanPath != null) OpenLanFile(lanPath);
        else ShowBoard();
    }

    static string? GetLanArgument(string[] args)
    {
        for (int i = 0; i < args.Length; i++)
        {
            string a = args[i] ?? "";
            if (a.Equals("--open-lan", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length) return args[i + 1];
            if (a.EndsWith(".lan", StringComparison.OrdinalIgnoreCase) && File.Exists(a)) return a;
            if (a.StartsWith("--open-lan=", StringComparison.OrdinalIgnoreCase))
            {
                string p = a.Substring("--open-lan=".Length).Trim('"');
                if (File.Exists(p)) return p;
            }
        }
        return null;
    }

    void HandleWake()
    {
        try
        {
            string pending = Path.Combine(DataRoot, "pending-lan.txt");
            if (File.Exists(pending))
            {
                string path = File.ReadAllText(pending).Trim();
                try { File.Delete(pending); } catch { }
                if (path.Length > 0) { OpenLanFile(path); return; }
            }
        }
        catch { }
        ShowBoard();
    }

    /// <summary>双击 .lan / 命令行打开：等白板窗口 Loaded 后切换成白板状态再导入。</summary>
    public void OpenLanFromModule(string path) => OpenLanFile(path);

    async void OpenLanFile(string path)
    {
        try
        {
            string full = Path.GetFullPath(path.Trim().Trim('"'));
            if (!File.Exists(full)) { ShowBoard(); return; }
            ShowBoard();
            for (int i = 0; i < 120; i++)
            {
                var b = FindBoard();
                if (b != null && b.IsLoaded)
                {
                    try { BoardHooks.RaiseEnterBoardMode(); } catch { }
                    await Task.Delay(120);
                    try { b.ImportLanFile(full); b.Activate(); } catch (Exception ex) { Log("打开 .lan 失败: " + ex.Message); }
                    StandaloneModuleHost.NotifyLanOpened(full);
                    return;
                }
                await Task.Delay(100);
            }
            Log("打开 .lan 超时：白板窗口尚未就绪 " + full);
        }
        catch (Exception ex) { Log("打开 .lan 参数失败: " + ex.Message); ShowBoard(); }
    }

    static void ForceStandaloneDefaults()
    {
        // 独立版不包含展台、课表、PDF、AI 等包；即便同机有主程序设置也绝不读取。
        try
        {
            if (AppSettings.VideoBoardEnabled) AppSettings.SetVideoBoardEnabled(false);
            AppSettings.SetTimetableEnabled(false);
        }
        catch { }
    }

    public static WhiteboardWindow? FindBoard() =>
        Current?.Windows.OfType<WhiteboardWindow>().FirstOrDefault(w => w.IsLoaded);

    public static void ShowBoard()
    {
        try
        {
            var existing = FindBoard();
            if (existing != null)
            {
                if (!existing.IsVisible) existing.Show();
                existing.Activate();
                return;
            }
            var w = new BoardFeature().Open("board") as WhiteboardWindow;
            if (w != null) { w.ShowInTaskbar = true; w.Title = "蓝小板独立白板"; }
        }
        catch (Exception ex)
        {
            Log("打开白板失败: " + ex);
            MessageBox.Show("白板没能打开。\n" + ex.Message, "蓝小板独立白板", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    public void SuspendBoards()
    {
        _suspended.Clear();
        foreach (Window w in Windows)
        {
            string n = w.GetType().Name;
            if ((n == "WhiteboardWindow" || n == "WhiteboardToolbar") && w.IsVisible)
            {
                _suspended.Add(w);
                try { w.Hide(); } catch { }
            }
        }
    }

    public void ResumeBoards()
    {
        foreach (var w in _suspended) { try { w.Show(); } catch { } }
        _suspended.Clear();
        var b = FindBoard();
        if (b != null && b.IsVisible) { try { b.Activate(); } catch { } }
    }

    public void ShowSettings()
    {
        var old = Windows.OfType<SettingsWindow>().FirstOrDefault();
        if (old != null) { old.Activate(); return; }
        SuspendBoards();
        var win = new SettingsWindow();
        try { win.ShowDialog(); } finally { ResumeBoards(); }
    }

    public void ShowFeedback(string tab = "feedback")
    {
        SuspendBoards();
        var win = new FeedbackWindow(tab);
        try { win.ShowDialog(); } finally { ResumeBoards(); }
    }

    public static void ExitApp()
    {
        try
        {
            foreach (var b in Current.Windows.OfType<WhiteboardWindow>().ToList())
                try { b.CloseAll(); } catch { }
            Current.Windows.OfType<Window>().Where(x => x is not WhiteboardWindow).ToList().ForEach(x => { try { x.Close(); } catch { } });
        }
        catch { }
        Current.Shutdown(0);
    }

    public static void ScheduleFactoryReset()
    {
        var exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "SideDockWhiteboard.exe");
        Process.Start(new ProcessStartInfo("cmd.exe",
            $"/c ping 127.0.0.1 -n 2 >nul & start \"\" \"{exe}\" --after-reset")
        { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
        ExitApp();
    }

    static void ResetDataDirectory()
    {
        try
        {
            foreach (var f in Directory.GetFiles(DataRoot)) File.Delete(f);
            foreach (var d in Directory.GetDirectories(DataRoot)) Directory.Delete(d, true);
            Log("白板已恢复出厂设置");
        }
        catch (Exception ex) { Log("重置失败: " + ex.Message); }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { StandaloneModuleHost.Shutdown(); } catch { }
        try { _tray?.Dispose(); } catch { }
        try { _mutex?.ReleaseMutex(); } catch { }
        try { _mutex?.Dispose(); _openEvent?.Dispose(); } catch { }
        base.OnExit(e);
    }

    public static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(DataRoot);
            File.AppendAllText(Path.Combine(DataRoot, "standalone.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}\r\n");
        }
        catch { }
    }
}
