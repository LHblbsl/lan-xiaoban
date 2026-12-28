using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Management;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;

namespace SideDock.Whiteboard.Setup;

public sealed class InstallProgress
{
    public int Percent { get; set; }
    public string Text { get; set; } = "";
}

public static class InstallerCore
{
    public const string AppExe = "SideDockWhiteboard.exe";
    public const string DisplayName = "蓝小板独立白板";
    static readonly string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string RunName = "SideDockWhiteboard";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\SideDockWhiteboard";
    const string LanProgId = "SideDockWhiteboard.LanFile";
    [DllImport("shell32.dll")] static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
    public static string DefaultDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "SideDockWhiteboard");

    public static void Log(string message)
    {
        string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] " + message + "\r\n";
        var targets = new List<string> { Path.Combine(Path.GetTempPath(), "SideDockWhiteboardSetup.log") };
        try { targets.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDockWhiteboard", "installer.log")); } catch { }
        try { targets.Add(Path.Combine(AppContext.BaseDirectory, "SideDockWhiteboardSetup.log")); } catch { }
        foreach (var target in targets)
        {
            try { File.AppendAllText(target, line); return; } catch { }
        }
    }

    static Stream Resource(string name)
    {
        var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
        if (s == null) throw new InvalidOperationException("安装包不完整：缺少 " + name);
        return s;
    }

    public static string PayloadVersion
    {
        get
        {
            using var z = new ZipArchive(Resource("payload.zip"), ZipArchiveMode.Read);
            var e = z.GetEntry("version.txt") ?? throw new InvalidOperationException("安装包不完整：payload.zip 缺少 version.txt。");
            using var r = new StreamReader(e.Open());
            string v = r.ReadToEnd().Trim();
            if (v.Length == 0 || v.Length >= 40) throw new InvalidOperationException("安装包 version.txt 内容无效。");
            return v;
        }
    }

    public static string ValidateDir(string dir)
    {
        if (string.IsNullOrWhiteSpace(dir)) return "请选择安装位置。";
        string full;
        try { full = Path.GetFullPath(dir.Trim().Trim('"')); } catch { return "安装位置不是有效的文件夹路径。"; }
        string root = Path.GetPathRoot(full) ?? "";
        if (string.Equals(full.TrimEnd('\\'), root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
            return "不能直接安装到磁盘根目录，请新建一个子文件夹。";
        if (full.Length > 180) return "安装路径太长了，请换一个短一些的文件夹。";
        string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if (full.StartsWith(win + "\\", StringComparison.OrdinalIgnoreCase)) return "不能安装到 Windows 系统目录。";
        // 避免把已有用户数据的目录（例如白板数据目录）当成程序目录整体替换掉。
        if (Directory.Exists(full) && !IsInstalled(full))
        {
            bool nonEmpty = false;
            try { nonEmpty = Directory.EnumerateFileSystemEntries(full).Any(); } catch { }
            if (nonEmpty) return "这个文件夹里已经有其他文件；为避免覆盖你的数据，请新建一个空文件夹。";
        }
        return "";
    }

    public static bool IsInstalled(string dir) => File.Exists(Path.Combine(dir, AppExe));

    public static async Task InstallAsync(string dir, bool desktop, bool autoStart, bool preserveIntegration, IProgress<InstallProgress> progress, CancellationToken ct = default)
    {
        await Task.Run(() => Install(dir, desktop, autoStart, preserveIntegration, progress, ct), ct).ConfigureAwait(false);
    }

    static void Report(IProgress<InstallProgress> p, int percent, string text)
    {
        try { p?.Report(new InstallProgress { Percent = Math.Max(0, Math.Min(100, percent)), Text = text }); } catch { }
    }

    public static void Install(string dir, bool desktop, bool autoStart, bool preserveIntegration, IProgress<InstallProgress> progress, CancellationToken ct = default)
    {
        string err = ValidateDir(dir); if (err.Length > 0) throw new InvalidOperationException(err);
        dir = Path.GetFullPath(dir.Trim().Trim('"')).TrimEnd('\\');
        string parent = Path.GetDirectoryName(dir) ?? throw new InvalidOperationException("无效的安装目录");
        string exe = Path.Combine(dir, AppExe);
        bool existed = File.Exists(exe);
        Log("开始安装：dir=" + dir + " existed=" + existed + " version=" + PayloadVersion + " desktop=" + desktop + " autostart=" + autoStart + " preserve=" + preserveIntegration);
        Report(progress, 2, "正在检查安装位置…");
        try { Directory.CreateDirectory(parent); } catch (Exception ex) { throw new InvalidOperationException("无法创建安装目录，请换一个当前用户可以写入的位置。\n" + ex.Message); }
        StopRunning(dir);
        ct.ThrowIfCancellationRequested();

        string id = Guid.NewGuid().ToString("N").Substring(0, 8);
        // 和主程序安装器一致：优先在目标目录的同一磁盘旁暂存，便于最后原子改名替换；
        // 若该位置不可写，再退到系统临时目录。
        string staging = dir + ".wbnew-" + id;
        string backup = dir + ".wbbackup-" + id;
        try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
        string stageError = "";
        try
        {
            Directory.CreateDirectory(staging);
            string probe = Path.Combine(staging, ".write_test");
            File.WriteAllText(probe, "ok"); File.Delete(probe);
        }
        catch (Exception ex)
        {
            stageError = ex.Message;
            Log("安装目标旁暂存不可写，改用系统临时目录：" + ex.Message);
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
            staging = Path.Combine(Path.GetTempPath(), "SideDockWhiteboardInstall-" + id);
            try
            {
                Directory.CreateDirectory(staging);
                string probe = Path.Combine(staging, ".write_test");
                File.WriteAllText(probe, "ok"); File.Delete(probe);
            }
            catch (Exception ex2)
            {
                throw new InvalidOperationException("无法创建安装暂存目录。请换一个你有写入权限的安装位置，或以管理员身份运行安装程序。\n目标目录：" + stageError + "\n临时目录：" + ex2.Message);
            }
        }
        try
        {
            Extract(dir, staging, progress, ct);
            if (!File.Exists(Path.Combine(staging, AppExe))) throw new InvalidOperationException("安装文件校验失败：找不到主程序。");
            EnsureWebView2(progress);
            ct.ThrowIfCancellationRequested();
            Report(progress, 91, "正在整理安装目录…");
            if (Directory.Exists(dir))
            {
                bool moved = false; Exception last = null;
                for (int i = 0; i < 12 && !moved; i++)
                {
                    try { Directory.Move(dir, backup); moved = true; }
                    catch (Exception ex) { last = ex; Thread.Sleep(250); StopRunning(dir); }
                }
                if (!moved) throw new InvalidOperationException("程序文件正在使用，暂时无法替换；请稍等几秒再试，旧版本没有改动。\n" + last?.Message);
            }
            try
            {
                try { Directory.Move(staging, dir); }
                catch (IOException) when (Directory.Exists(staging) && !Directory.Exists(dir))
                {
                    // 目标盘与系统临时目录不在同一卷时目录不能直接 Move：逐文件复制。
                    CopyDirectory(staging, dir);
                    try { Directory.Delete(staging, true); } catch { }
                }
            }
            catch (Exception ex)
            {
                try { if (Directory.Exists(dir)) Directory.Delete(dir, true); if (Directory.Exists(backup)) Directory.Move(backup, dir); } catch { }
                throw new InvalidOperationException("无法把新文件放进安装目录，已恢复旧版本。\n" + ex.Message);
            }
            try { if (Directory.Exists(backup)) Directory.Delete(backup, true); } catch (Exception ex) { Log("备份目录稍后清理失败：" + ex.Message); }
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch { }
        }

        Report(progress, 95, "正在创建快捷方式与卸载信息…");
        Directory.CreateDirectory(dir);
        RegisterUninstall(dir);
        // 静默升级时保留用户是否启用 .lan 关联的选择；只有当前仍关联时才刷新路径。
        if (!preserveIntegration || IsLanAssociated()) RegisterLanAssociation(exe);
        CreateStartMenuShortcut(dir);
        bool alreadyDesktop = File.Exists(DesktopShortcut);
        bool alreadyAuto = IsAutoStartEnabled(exe);
        if (!preserveIntegration)
        {
            // UI 启动安装后还会用 --set-startup 把选择写入 AppSettings，并由程序自己管理 Run 值。
            ApplyAutoStart(autoStart, exe);
            if (desktop) CreateDesktopShortcut(dir); else TryDelete(DesktopShortcut);
            try
            {
                // 即使用户装完直接点了右上角关闭、没有马上启动，也把本次自启动选择交给首次启动写成设置。
                string data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDockWhiteboard");
                Directory.CreateDirectory(data);
                File.WriteAllText(Path.Combine(data, "install-startup-pref.txt"), autoStart ? "1" : "0");
            }
            catch (Exception ex) { Log("写首次启动偏好失败：" + ex.Message); }
        }
        else
        {
            // 静默升级保留用户原来的桌面图标和自启动选择。
            Log("静默升级保留集成选项：desktop=" + alreadyDesktop + " autoStart=" + alreadyAuto);
        }
        Report(progress, 100, "安装完成");
        Log("安装成功：" + dir);
    }

    static void CopyDirectory(string from, string to)
    {
        Directory.CreateDirectory(to);
        foreach (var file in Directory.GetFiles(from))
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true);
        foreach (var sub in Directory.GetDirectories(from))
            CopyDirectory(sub, Path.Combine(to, Path.GetFileName(sub)));
    }

    static void Extract(string finalDir, string staging, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        using var payload = Resource("payload.zip");
        using var zip = new ZipArchive(payload, ZipArchiveMode.Read);
        var entries = zip.Entries.ToList();
        int total = Math.Max(1, entries.Count), done = 0;
        long extracted = 0; var sw = Stopwatch.StartNew(); long lastReport = -100;
        foreach (var e in entries)
        {
            ct.ThrowIfCancellationRequested();
            string rel = e.FullName.Replace('/', '\\').TrimStart('\\');
            if (rel.Length == 0) { done++; continue; }
            string target = Path.GetFullPath(Path.Combine(staging, rel));
            if (!target.StartsWith(staging + "\\", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("安装清单包含非法路径。");
            if (rel.EndsWith("\\"))
            {
                Directory.CreateDirectory(target); done++; continue;
            }
            string parent = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            using (var inp = e.Open())
            using (var outF = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
                inp.CopyTo(outF, 1 << 16);
            try { File.SetLastWriteTimeUtc(target, e.LastWriteTime.UtcDateTime); } catch { }
            extracted += e.Length; done++;
            if (sw.ElapsedMilliseconds - lastReport > 65 || done == total)
            {
                lastReport = sw.ElapsedMilliseconds;
                int pct = 4 + (int)(done * 82L / total);
                string text = done == total ? "文件已就位，正在检查运行环境…" : "正在放置白板文件… " + done + " / " + total;
                Report(progress, pct, text);
            }
        }
        Log("解压完成：" + done + " 个条目，" + Math.Round(extracted / 1048576.0, 1) + " MB");
    }

    static bool IsAutoStartEnabled(string exe)
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return !string.IsNullOrEmpty(k?.GetValue(RunName) as string); } catch { return false; }
    }

    public static void ApplyAutoStart(bool enable, string exe)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (k == null) return;
            if (enable) k.SetValue(RunName, "\"" + Path.Combine(exe) + "\"", RegistryValueKind.String);
            else k.DeleteValue(RunName, false);
            Log("自启动=" + enable);
        }
        catch (Exception ex) { Log("写自启动失败：" + ex.Message); }
    }

    static void StopRunning(string dir)
    {
        string dirPrefix = dir.TrimEnd('\\') + "\\";
        for (int pass = 0; pass < 3; pass++)
        {
            try
            {
                using var s = new ManagementObjectSearcher(
                    "SELECT ProcessId,Name,ExecutablePath,CommandLine FROM Win32_Process WHERE Name='SideDockWhiteboard.exe' OR Name='msedgewebview2.exe'");
                foreach (ManagementObject o in s.Get())
                {
                    try
                    {
                        string name = Convert.ToString(o["Name"]) ?? "";
                        string exePath = Convert.ToString(o["ExecutablePath"]) ?? "";
                        string cmd = Convert.ToString(o["CommandLine"]) ?? "";
                        bool match;
                        if (name.Equals("SideDockWhiteboard.exe", StringComparison.OrdinalIgnoreCase))
                        {
                            match = exePath.Length > 0
                                ? exePath.StartsWith(dirPrefix, StringComparison.OrdinalIgnoreCase)
                                : cmd.IndexOf(dir, StringComparison.OrdinalIgnoreCase) >= 0;
                        }
                        else
                        {
                            match = cmd.IndexOf("SideDockWhiteboard", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                    cmd.IndexOf(dir, StringComparison.OrdinalIgnoreCase) >= 0;
                        }
                        if (!match) continue;
                        int pid = Convert.ToInt32(o["ProcessId"]);
                        Log("关闭运行中的独立白板相关进程 " + name + " PID=" + pid);
                        try
                        {
                            using var p = Process.GetProcessById(pid);
                            p.Kill();
                            p.WaitForExit(3000);
                        }
                        catch { }
                    }
                    catch { }
                }
            }
            catch { }
            Thread.Sleep(280);
        }
    }

    public static void RegisterUninstall(string dir)
    {
        try
        {
            string exe = Path.Combine(dir, AppExe);
            using var k = Registry.CurrentUser.CreateSubKey(UninstallKey);
            k.SetValue("DisplayName", DisplayName, RegistryValueKind.String);
            k.SetValue("DisplayVersion", PayloadVersion, RegistryValueKind.String);
            k.SetValue("Publisher", "蓝小板", RegistryValueKind.String);
            k.SetValue("DisplayIcon", exe + ",0", RegistryValueKind.String);
            k.SetValue("InstallLocation", dir, RegistryValueKind.String);
            k.SetValue("UninstallString", "\"" + exe + "\" --uninstall", RegistryValueKind.String);
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            try { k.SetValue("EstimatedSize", (int)Math.Min(int.MaxValue, DirSize(new DirectoryInfo(dir)) / 1024), RegistryValueKind.DWord); } catch { }
        }
        catch (Exception ex) { Log("注册卸载信息失败：" + ex.Message); }
    }

    static bool IsLanAssociated()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\.lan");
            return string.Equals(k?.GetValue("") as string, LanProgId, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    static void RegisterLanAssociation(string exe)
    {
        try
        {
            using (var cls = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.lan"))
            {
                string prev = cls.GetValue("") as string ?? "";
                if (!string.Equals(prev, LanProgId, StringComparison.OrdinalIgnoreCase))
                {
                    using var st = Registry.CurrentUser.CreateSubKey(@"Software\SideDockWhiteboard");
                    if (st.GetValue("LanPrevious") == null) st.SetValue("LanPrevious", prev, RegistryValueKind.String);
                }
                cls.SetValue("", LanProgId, RegistryValueKind.String);
                cls.SetValue("Content Type", "application/x-sidedock-lan", RegistryValueKind.String);
            }
            using (var p = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + LanProgId))
            {
                p.SetValue("", "蓝小板独立白板画板文档", RegistryValueKind.String);
                using var icon = p.CreateSubKey("DefaultIcon"); icon.SetValue("", "\"" + exe + "\",0", RegistryValueKind.String);
                using var open = p.CreateSubKey(@"shell\open\command"); open.SetValue("", "\"" + exe + "\" \"%1\"", RegistryValueKind.String);
            }
            using (var app = Registry.CurrentUser.CreateSubKey(@"Software\Classes\Applications\SideDockWhiteboard.exe"))
            {
                app.SetValue("FriendlyAppName", "蓝小板独立白板", RegistryValueKind.String);
                using var sup = app.CreateSubKey("SupportedTypes"); sup.SetValue(".lan", "", RegistryValueKind.String);
            }
            try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch { }
            Log(".lan 文件关联已登记。");
        }
        catch (Exception ex) { Log("登记 .lan 关联失败：" + ex.Message); }
    }

    static long DirSize(DirectoryInfo d)
    {
        long n = 0;
        foreach (var f in d.GetFiles()) { try { n += f.Length; } catch { } }
        foreach (var sub in d.GetDirectories()) { try { n += DirSize(sub); } catch { } }
        return n;
    }

    static void CreateShortcut(string lnk, string dir, string description)
    {
        string exe = Path.Combine(dir, AppExe);
        Type shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null) throw new InvalidOperationException("系统缺少 WScript.Shell，无法创建快捷方式。");
        dynamic shell = Activator.CreateInstance(shellType);
        dynamic sc = shell.CreateShortcut(lnk);
        sc.TargetPath = exe;
        sc.WorkingDirectory = dir;
        sc.IconLocation = exe + ",0";
        sc.Description = description;
        sc.Save();
    }

    public static string DesktopShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), DisplayName + ".lnk");
    public static string StartMenuShortcut => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), DisplayName + ".lnk");

    static void CreateStartMenuShortcut(string dir)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(StartMenuShortcut)); CreateShortcut(StartMenuShortcut, dir, "蓝小板独立白板"); }
        catch (Exception ex) { Log("开始菜单快捷方式失败：" + ex.Message); }
    }
    static void CreateDesktopShortcut(string dir)
    {
        try { CreateShortcut(DesktopShortcut, dir, "蓝小板独立白板"); } catch (Exception ex) { Log("桌面快捷方式失败：" + ex.Message); }
    }
    static void TryDelete(string f) { try { if (File.Exists(f)) File.Delete(f); } catch { } }

    static bool HasWebView2()
    {
        try
        {
            foreach (var root in new[] { Registry.LocalMachine, Registry.CurrentUser })
                using (var k = root.OpenSubKey(@"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"))
                {
                    string v = k?.GetValue("pv") as string ?? "";
                    if (v.Length > 0 && v != "0.0.0.0") return true;
                }
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            string dir = Path.Combine(pf, "Microsoft", "EdgeWebView", "Application");
            return Directory.Exists(dir) && Directory.GetDirectories(dir).Any(x => File.Exists(Path.Combine(x, "msedgewebview2.exe")));
        }
        catch { return false; }
    }

    static void EnsureWebView2(IProgress<InstallProgress> progress)
    {
        if (HasWebView2()) return;
        Report(progress, 89, "正在准备系统 WebView2 运行环境…");
        string temp = Path.Combine(Path.GetTempPath(), "SideDockWhiteboard-WebView2Setup.exe");
        try
        {
            using var inp = Resource("MicrosoftEdgeWebview2Setup.exe");
            using (var outF = File.Create(temp)) inp.CopyTo(outF);
            using var p = Process.Start(new ProcessStartInfo(temp, "/silent /install") { UseShellExecute = false, CreateNoWindow = true });
            if (p != null)
            {
                if (!p.WaitForExit(240000)) { try { p.Kill(); } catch { } throw new InvalidOperationException("WebView2 运行环境安装超时，请检查网络后重试。"); }
                Log("WebView2 bootstrapper exit=" + p.ExitCode);
            }
            if (!HasWebView2()) throw new InvalidOperationException("系统缺少 WebView2 运行环境，自动安装没有成功。请联网后重新运行安装程序。");
        }
        catch (InvalidOperationException) { throw; }
        catch (Exception ex) { throw new InvalidOperationException("系统缺少 WebView2 运行环境，自动安装失败：" + ex.Message); }
        finally { TryDelete(temp); }
    }

    public static void Launch(string dir, bool guide, bool? setAutoStart)
    {
        string exe = Path.Combine(dir, AppExe);
        if (!File.Exists(exe)) throw new InvalidOperationException("找不到独立白板主程序：" + exe);
        string args = (guide ? "--guide" : "--skip-guide");
        if (setAutoStart.HasValue) args += " --set-startup=" + (setAutoStart.Value ? "1" : "0");
        Log("启动独立白板：" + exe + " " + args);
        Process.Start(new ProcessStartInfo(exe, args) { WorkingDirectory = dir, UseShellExecute = true });
    }

    public static int RunSilent(string[] args)
    {
        string log = Path.Combine(Path.GetTempPath(), "SideDockWhiteboardSetup.log");
        try { File.WriteAllText(log, ""); } catch { }
        string Value(string flag)
        {
            int i = Array.FindIndex(args, a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
            if (i < 0) return null;
            if (i + 1 >= args.Length) throw new InvalidOperationException(flag + " 缺少参数值。");
            return args[i + 1];
        }
        bool Has(string flag) => args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));
        string dir = Value("--dir") ?? DefaultDir;
        bool existed = IsInstalled(dir);
        bool noRelaunch = Has("--no-relaunch");
        bool relaunch = !noRelaunch && (Has("--relaunch") || existed);
        bool desktop = existed ? true : !Has("--no-desktop");
        bool autostart = existed ? true : !Has("--no-autostart");
        Install(dir, desktop, autostart, existed, new SyncProgress(), CancellationToken.None);
        if (relaunch) Launch(Path.GetFullPath(dir), false, null);
        return 0;
    }

    sealed class SyncProgress : IProgress<InstallProgress>
    {
        public void Report(InstallProgress value) => Log(value.Percent + "% " + value.Text);
    }
}
