using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace SideDock.Whiteboard.Standalone;

public static class Uninstaller
{
    static string Ps(string s) => "'" + (s ?? "").Replace("'", "''") + "'";

    public static void Start(bool deleteUserData)
    {
        if (App.IsPortable)
        {
            // 绿色版只移除它自己的开机启动项，绝不删除用户解压出来的文件夹。
            try { Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true)?.DeleteValue("SideDockWhiteboard", false); } catch { }
            return;
        }
        LanAssociation.Unregister();
        string exeDir = AppContext.BaseDirectory.TrimEnd('\\');
        string data = App.DataRoot;
        string desktop = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "蓝小板独立白板.lnk");
        string startMenu = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "蓝小板独立白板.lnk");
        string scriptFile = Path.Combine(Path.GetTempPath(), "SideDockWhiteboard-uninstall-" + Guid.NewGuid().ToString("N") + ".ps1");

        try { Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true)?.DeleteValue("SideDockWhiteboard", false); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\SideDockWhiteboard", false); } catch { }
        try { if (File.Exists(desktop)) File.Delete(desktop); } catch { }
        try { if (File.Exists(startMenu)) File.Delete(startMenu); } catch { }

        var lines = new List<string>
        {
            "$ErrorActionPreference = 'SilentlyContinue'",
            "Wait-Process -Id " + Environment.ProcessId + " -Timeout 20",
            "Start-Sleep -Milliseconds 900",
            "for ($i = 0; $i -lt 30; $i++) {",
            "  Remove-Item -LiteralPath " + Ps(exeDir) + " -Recurse -Force",
            "  if (-not (Test-Path -LiteralPath " + Ps(exeDir) + ")) { break }",
            "  Start-Sleep -Milliseconds 500",
            "}",
            "Remove-Item -LiteralPath " + Ps(desktop) + " -Force",
            "Remove-Item -LiteralPath " + Ps(startMenu) + " -Force"
        };
        if (deleteUserData)
        {
            lines.Add("Remove-Item -LiteralPath " + Ps(data) + " -Recurse -Force");
            lines.Add("Remove-Item -LiteralPath 'HKCU:\\Software\\SideDockWhiteboard' -Recurse -Force");
        }
        lines.Add("Remove-Item -LiteralPath " + Ps(scriptFile) + " -Force");
        Directory.CreateDirectory(Path.GetTempPath());
        File.WriteAllText(scriptFile, string.Join("\r\n", lines), new UTF8Encoding(true));
        Process.Start(new ProcessStartInfo("powershell.exe",
            "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + scriptFile + "\"")
        { UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden })?.Dispose();
    }
}
