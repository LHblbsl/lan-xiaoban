using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace SideDock.Whiteboard.Standalone;

/// <summary>独立白板自己的 .lan 关联；与主蓝小板分开登记，卸载时还原之前默认程序。</summary>
public static class LanAssociation
{
    const string ProgId = "SideDockWhiteboard.LanFile";
    [DllImport("shell32.dll")] static extern void SHChangeNotify(int eventId, uint flags, IntPtr item1, IntPtr item2);
    static void Notify() { try { SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero); } catch { } }

    public static bool IsRegistered()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Classes\.lan");
            return string.Equals(k?.GetValue("") as string, ProgId, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static bool Register(string? exe = null)
    {
        try
        {
            exe = exe ?? Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "SideDockWhiteboard.exe");
            using (var cls = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.lan"))
            {
                string prev = cls.GetValue("") as string ?? "";
                if (!string.Equals(prev, ProgId, StringComparison.OrdinalIgnoreCase))
                {
                    using var st = Registry.CurrentUser.CreateSubKey(@"Software\SideDockWhiteboard");
                    if (st.GetValue("LanPrevious") == null) st.SetValue("LanPrevious", prev, RegistryValueKind.String);
                }
                cls.SetValue("", ProgId, RegistryValueKind.String);
                cls.SetValue("Content Type", "application/x-sidedock-lan", RegistryValueKind.String);
            }
            using (var p = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ProgId))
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
            Notify();
            return true;
        }
        catch (Exception ex) { App.Log("注册 .lan 关联失败: " + ex.Message); return false; }
    }

    public static void Unregister()
    {
        try
        {
            using (var k = Registry.CurrentUser.CreateSubKey(@"Software\SideDockWhiteboard"))
            {
                string prev = k.GetValue("LanPrevious") as string ?? "";
                using var cls = Registry.CurrentUser.CreateSubKey(@"Software\Classes\.lan");
                if (string.Equals(cls.GetValue("") as string, ProgId, StringComparison.OrdinalIgnoreCase))
                {
                    if (prev.Length > 0) cls.SetValue("", prev, RegistryValueKind.String);
                    else cls.DeleteValue("", false);
                }
                k.DeleteValue("LanPrevious", false);
            }
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\" + ProgId, false);
            try
            {
                using var app = Registry.CurrentUser.OpenSubKey(@"Software\Classes\Applications\SideDockWhiteboard.exe", true);
                app?.DeleteSubKeyTree("SupportedTypes", false);
            } catch { }
            Notify();
        }
        catch (Exception ex) { App.Log("移除 .lan 关联失败: " + ex.Message); }
    }
}
