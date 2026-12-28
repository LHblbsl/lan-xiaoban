using System.Windows;
using SideDock.Whiteboard.Standalone.Cloud;
using AppVersion = SideDock.Cloud.AppVersion;

namespace SideDock.Whiteboard.Standalone;

public partial class SettingsWindow : Window
{
    bool _loading = true;
    WbRelease? _latest;
    bool _downloading;

    public SettingsWindow()
    {
        InitializeComponent();
        FingerprintText.Text = "本机设备指纹码：" + StandaloneCloud.DeviceId;
        VersionText.Text = "当前版本：" + AppVersion.Current + "（独立白板通道）";
        if (App.IsPortable)
        {
            UninstallBtn.Content = "绿色版无需卸载（直接删除文件夹）";
            UninstallBtn.IsEnabled = false;
            UninstallBtn.ToolTip = "绿色版不写安装信息。关闭程序后直接删除整个绿色版文件夹即可；先在设置里关闭开机自启动。";
            AutoUpdateChk.IsEnabled = false;
            AutoUpdateChk.ToolTip = "绿色版不通过安装器自动更新，请手动下载新版压缩包解压覆盖。";
        }
        AutoStartChk.IsChecked = AppSettings.StartWithWindows;
        AutoUpdateChk.IsChecked = StandaloneCloud.Config.AutoCheckUpdates;
        LanAssocChk.IsChecked = LanAssociation.IsRegistered();
        ScaleSlider.Value = AppSettings.ToolbarScale;
        OpacitySlider.Value = AppSettings.ToolbarOpacity;
        ScaleValueText.Text = Math.Round(ScaleSlider.Value * 100) + "%";
        OpacityValueText.Text = Math.Round(OpacitySlider.Value * 100) + "%";
        if (StandaloneCloud.Cache.LatestRelease != null)
        {
            _latest = StandaloneCloud.Cache.LatestRelease;
            ShowRelease(_latest);
        }
        _loading = false;
        Loaded += async (_, _) => await AutoCheckAsync();
    }

    async Task AutoCheckAsync()
    {
        if (!StandaloneCloud.Config.AutoCheckUpdates || _latest != null) return;
        try { await CheckAsync(false); } catch { UpdateStatusText.Text = "暂时连不上更新服务器，稍后可手动重试。"; }
    }

    void AutoStart_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool on = AutoStartChk.IsChecked == true;
        AppSettings.SetStartWithWindows(on);
        AppSettings.SyncStartWithWindows();
        UpdateStatusText.Text = on ? "已开启开机自动启动。" : "已关闭开机自动启动。";
    }

    void AutoUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        StandaloneCloud.SaveAutoUpdate(AutoUpdateChk.IsChecked == true);
    }

    void LanAssoc_Click(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (LanAssocChk.IsChecked == true)
        {
            bool ok = LanAssociation.Register();
            if (!ok) { LanAssocChk.IsChecked = false; UpdateStatusText.Text = "关联 .lan 失败，请检查当前用户的注册表权限。"; }
            else UpdateStatusText.Text = "已把 .lan 关联到独立白板；双击 .lan 会直接打开。";
        }
        else
        {
            LanAssociation.Unregister();
            UpdateStatusText.Text = "已取消 .lan 关联。";
        }
    }

    void ScaleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ScaleValueText == null) return;
        ScaleValueText.Text = Math.Round(e.NewValue * 100) + "%";
        if (_loading) return;
        AppSettings.SetToolbarScale(e.NewValue);
    }

    void OpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityValueText == null) return;
        OpacityValueText.Text = Math.Round(e.NewValue * 100) + "%";
        if (_loading) return;
        AppSettings.SetToolbarOpacity(e.NewValue);
    }

    void Feedback_Click(object sender, RoutedEventArgs e)
    {
        var w = new FeedbackWindow("feedback") { Owner = this };
        w.ShowDialog();
    }

    void Community_Click(object sender, RoutedEventArgs e)
    {
        var w = new FeedbackWindow("community") { Owner = this };
        w.ShowDialog();
    }

    void CopyFingerprint_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(StandaloneCloud.DeviceId); UpdateStatusText.Text = "设备指纹码已复制。"; } catch { }
    }

    async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_downloading) return;
        CheckUpdateBtn.IsEnabled = false;
        try { await CheckAsync(true); }
        catch (Exception ex) { UpdateStatusText.Text = "检查更新失败：" + ex.Message; }
        finally { CheckUpdateBtn.IsEnabled = true; }
    }

    async Task CheckAsync(bool manual)
    {
        UpdateStatusText.Text = "正在连接白板独立更新通道…";
        var rel = await StandaloneCloud.CheckForUpdateAsync(manual);
        if (rel == null)
        {
            _latest = null;
            InstallUpdateBtn.Visibility = Visibility.Collapsed;
            UpdateStatusText.Text = "当前已是最新版本。";
            return;
        }
        _latest = rel;
        ShowRelease(rel);
    }

    void ShowRelease(WbRelease release)
    {
        UpdateStatusText.Text = $"发现新版本 {release.Version}（当前 {AppVersion.Current}）"
            + (string.IsNullOrWhiteSpace(release.Notes) ? "" : "\n" + release.Notes);
        if (App.IsPortable)
        {
            UpdateStatusText.Text += "\n绿色版请下载新版压缩包后解压覆盖，不使用安装器自动更新。";
            InstallUpdateBtn.Visibility = Visibility.Collapsed;
            return;
        }
        InstallUpdateBtn.Visibility = Visibility.Visible;
        InstallUpdateBtn.Content = "下载并安装 " + release.Version;
    }

    async void InstallUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (App.IsPortable || _downloading || _latest == null) return;
        if (MessageBox.Show(this, "现在下载并安装更新？安装时会自动关闭当前白板，白板数据不会受影响。", "独立白板更新",
                MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        _downloading = true;
        CheckUpdateBtn.IsEnabled = false; InstallUpdateBtn.IsEnabled = false;
        UpdateProgress.Visibility = Visibility.Visible; UpdateProgress.Value = 0;
        try
        {
            UpdateStatusText.Text = "正在下载安装包…";
            var progress = new Progress<int>(p => { UpdateProgress.Value = p; UpdateStatusText.Text = $"正在下载安装包… {p}%"; });
            var file = await StandaloneCloud.DownloadUpdateAsync(_latest, progress);
            if (string.IsNullOrEmpty(file))
            {
                UpdateStatusText.Text = "下载或 SHA256 校验失败，安装包已丢弃；当前版本不受影响。";
                return;
            }
            UpdateStatusText.Text = "校验通过，正在启动独立安装程序…";
            StandaloneCloud.LaunchInstaller(file);
        }
        catch (Exception ex) { UpdateStatusText.Text = "更新失败：" + ex.Message; }
        finally
        {
            _downloading = false; CheckUpdateBtn.IsEnabled = true; InstallUpdateBtn.IsEnabled = true;
            UpdateProgress.Visibility = Visibility.Collapsed;
        }
    }

    void FactoryReset_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this,
                "恢复白板出厂设置？\n\n本机全部白板页面、笔迹、设置、待发反馈都会被彻底清除，无法撤销。\n清除后会重新进入新手引导。",
                "恢复出厂设置", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        App.ScheduleFactoryReset();
    }

    void Uninstall_Click(object sender, RoutedEventArgs e)
    {
        var r = MessageBox.Show(this,
            "确定卸载蓝小板独立白板？\n\n「是」：卸载程序，并删除本机白板作品、设置和云端身份。\n「否」：只卸载程序，把白板作品留在本机。\n「取消」：暂不卸载。",
            "卸载独立白板", MessageBoxButton.YesNoCancel, MessageBoxImage.Warning);
        if (r == MessageBoxResult.Cancel) return;
        if (!Uninstaller.Start(r == MessageBoxResult.Yes))
        {
            UpdateStatusText.Text = "没有拿到管理员权限，未能启动卸载。请重试并在弹窗中选择「是」。";
            return;
        }
        App.ExitApp();
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
