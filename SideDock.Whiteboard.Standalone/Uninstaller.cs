using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using Microsoft.Win32;

namespace SideDock.Whiteboard.Standalone;

public static class Uninstaller
{
    static string Ps(string s) => "'" + (s ?? "").Replace("'", "''") + "'";

    /// <summary>返回 false 表示没能启动提权卸载脚本（例如用户在 UAC 弹窗点了取消）。</summary>
    public static bool Start(bool deleteUserData)
    {
        if (App.IsPortable)
        {
            // 绿色版只移除它自己的开机启动项，绝不删除用户解压出来的文件夹。
            try { Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true)?.DeleteValue("SideDockWhiteboard", false); } catch { }
            return true;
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
            "$ErrorActionPreference = 'Continue'",
            "$log = Join-Path $env:TEMP 'SideDockWhiteboard-uninstall.log'",
            "function Write-Log([string]$m) { Add-Content -LiteralPath $log -Value ('[{0}] {1}' -f (Get-Date -Format 'yyyy-MM-dd HH:mm:ss'), $m) -Encoding UTF8 -ErrorAction SilentlyContinue }",
            "Write-Log ('开始卸载：' + " + Ps(exeDir) + ")",
            "Wait-Process -Id " + Environment.ProcessId + " -Timeout 20 -ErrorAction SilentlyContinue",
            "Start-Sleep -Milliseconds 900",
            "for ($i = 0; $i -lt 40; $i++) {",
            "  if (-not (Test-Path -LiteralPath " + Ps(exeDir) + ")) { break }",
            "  try { Remove-Item -LiteralPath " + Ps(exeDir) + " -Recurse -Force -ErrorAction Stop } catch { Write-Log ('删除程序目录重试 ' + $i + '：' + $_.Exception.Message) }",
            "  if (Test-Path -LiteralPath " + Ps(exeDir) + ") { Start-Sleep -Milliseconds 500 }",
            "}",
            "if (Test-Path -LiteralPath " + Ps(exeDir) + ") { Write-Log '卸载未完成：程序目录仍存在' } else { Write-Log '程序目录已删除' }",
            "Remove-Item -LiteralPath " + Ps(desktop) + " -Force -ErrorAction SilentlyContinue",
            "Remove-Item -LiteralPath " + Ps(startMenu) + " -Force -ErrorAction SilentlyContinue"
        };
        if (deleteUserData)
        {
            lines.Add("Remove-Item -LiteralPath " + Ps(data) + " -Recurse -Force -ErrorAction SilentlyContinue");
            lines.Add("Remove-Item -LiteralPath 'HKCU:\\Software\\SideDockWhiteboard' -Recurse -Force -ErrorAction SilentlyContinue");
        }
        lines.Add("Remove-Item -LiteralPath " + Ps(scriptFile) + " -Force -ErrorAction SilentlyContinue");
        try
        {
            Directory.CreateDirectory(Path.GetTempPath());
            File.WriteAllText(scriptFile, string.Join("\r\n", lines), new UTF8Encoding(true));
            // 安装目录通常在 Program Files，当前进程只有 asInvoker 权限；必须用 runas 提权才能删除。
            Process.Start(new ProcessStartInfo("powershell.exe",
                "-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + scriptFile + "\"")
            { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden })?.Dispose();
            return true;
        }
        catch (Win32Exception ex)
        {
            App.Log("启动卸载脚本失败（可能取消了管理员授权）: " + ex.Message);
            try { if (File.Exists(scriptFile)) File.Delete(scriptFile); } catch { }
            return false;
        }
        catch (Exception ex)
        {
            App.Log("启动卸载脚本失败: " + ex.Message);
            try { if (File.Exists(scriptFile)) File.Delete(scriptFile); } catch { }
            return false;
        }
    }
}
