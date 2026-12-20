using System.Diagnostics;
using System.Drawing;
using System.Windows;
using Forms = System.Windows.Forms;

namespace SideDock.Whiteboard.Standalone;

/// <summary>The outer management entry: exactly four tray commands, whiteboard icon.</summary>
public sealed class TrayManager : IDisposable
{
    readonly Forms.NotifyIcon _icon;
    readonly Forms.ContextMenuStrip _menu = new();

    public TrayManager()
    {
        _menu.Items.Add("打开白板", null, (_, _) => OnUi(App.ShowBoard));
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("打开主设置", null, (_, _) => OnUi(() => ((App)System.Windows.Application.Current).ShowSettings()));
        _menu.Items.Add("反馈", null, (_, _) => OnUi(() => ((App)System.Windows.Application.Current).ShowFeedback("feedback")));
        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("退出白板", null, (_, _) => OnUi(App.ExitApp));
        _icon = new Forms.NotifyIcon
        {
            Text = "蓝小板独立白板",
            Icon = Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName!),
            ContextMenuStrip = _menu,
            Visible = true
        };
        _icon.DoubleClick += (_, _) => OnUi(App.ShowBoard);
    }

    static void OnUi(Action action) => System.Windows.Application.Current?.Dispatcher.BeginInvoke(action);
    public void Dispose() { _icon.Visible = false; _icon.Dispose(); _menu.Dispose(); }
}
