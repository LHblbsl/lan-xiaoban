using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;

namespace SideDock.Whiteboard.Setup;

public partial class App : Application
{
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] static extern bool GetTokenInformation(IntPtr token, int infoClass, IntPtr info, int length, out int returned);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthorityCount(IntPtr sid);
    [DllImport("advapi32.dll")] static extern IntPtr GetSidSubAuthority(IntPtr sid, uint index);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);

    static int IntegrityRid()
    {
        IntPtr token = IntPtr.Zero, buf = IntPtr.Zero;
        try
        {
            if (!OpenProcessToken(GetCurrentProcess(), 8, out token)) return 0;
            int len = 0; GetTokenInformation(token, 25, IntPtr.Zero, 0, out len);
            if (len <= 0) return 0;
            buf = Marshal.AllocHGlobal(len);
            if (!GetTokenInformation(token, 25, buf, len, out len)) return 0;
            IntPtr sid = Marshal.ReadIntPtr(buf);
            int count = Marshal.ReadByte(GetSidSubAuthorityCount(sid));
            if (count <= 0) return 0;
            return Marshal.ReadInt32(GetSidSubAuthority(sid, (uint)(count - 1)));
        }
        catch { return 0; }
        finally { if (buf != IntPtr.Zero) Marshal.FreeHGlobal(buf); if (token != IntPtr.Zero) CloseHandle(token); }
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // 正常的资源管理器 / 管理员启动会带着 requireAdministrator 清单以高完整性运行。
        // 若被自动化启动器强行降为 Low Integrity，Windows 会拒绝写入用户目录；这时不要
        // 假装还能安装，直接告诉用户怎么重新启动。
        if (IntegrityRid() is > 0 and < 0x2000)
        {
            MessageBox.Show("安装程序没有拿到 Windows 管理员权限，所以无法写入安装目录。\n\n请到文件资源管理器里找到安装包，右键选择「以管理员身份运行」。\n（如果文件是从浏览器下载的，请先点「保留 / 仍要运行」。）",
                "蓝小板独立白板 · 请以管理员身份运行", MessageBoxButton.OK, MessageBoxImage.Warning);
            Shutdown(1);
            return;
        }
        bool silent = e.Args.Any(x => x.Equals("--silent", StringComparison.OrdinalIgnoreCase));
        if (silent)
        {
            int code = 1;
            try
            {
                code = InstallerCore.RunSilent(e.Args);
            }
            catch (Exception ex)
            {
                InstallerCore.Log("silent failed: " + ex);
                try { MessageBox.Show("更新没有安装成功：\n" + ex.Message + "\n\n旧版本仍可使用。", "独立白板更新失败", MessageBoxButton.OK, MessageBoxImage.Warning); } catch { }
            }
            Shutdown(code);
            return;
        }
        var win = new SetupWindow();
        MainWindow = win;
        win.Show();
    }
}
