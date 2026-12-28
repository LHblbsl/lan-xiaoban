using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Forms = System.Windows.Forms;

namespace SideDock.Whiteboard.Setup;

public partial class SetupWindow : Window
{
    bool _installing;
    bool _installed;
    string _dir = InstallerCore.DefaultDir;

    public SetupWindow()
    {
        InitializeComponent();
        PathBox.Text = _dir;
        VersionLabel.Text = "安装程序 v" + InstallerCore.PayloadVersion;
        Loaded += async (_, _) => await PlayIntroAsync();
        Closing += SetupWindow_Closing;
    }

    async Task PlayIntroAsync()
    {
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        Card.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(260)) { EasingFunction = ease });
        CardScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(.955, 1, TimeSpan.FromMilliseconds(470)) { EasingFunction = ease });
        CardScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(.955, 1, TimeSpan.FromMilliseconds(470)) { EasingFunction = ease });
        CardShift.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(22, 0, TimeSpan.FromMilliseconds(470)) { EasingFunction = ease });
        await Task.Delay(100);
    }

    static void Reveal(FrameworkElement el, double yOffset = 18)
    {
        el.Visibility = Visibility.Visible;
        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var tt = new TranslateTransform(0, yOffset);
        el.RenderTransform = tt;
        el.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(300)) { EasingFunction = ease });
        tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(yOffset, 0, TimeSpan.FromMilliseconds(440)) { EasingFunction = ease });
    }

    void Header_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) try { DragMove(); } catch { }
    }

    void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (_installing) return;
        using var dlg = new Forms.FolderBrowserDialog
        {
            Description = "选择独立白板的安装文件夹", ShowNewFolderButton = true,
            SelectedPath = System.IO.Directory.Exists(PathBox.Text) ? PathBox.Text : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
        };
        if (dlg.ShowDialog() == Forms.DialogResult.OK)
            PathBox.Text = System.IO.Path.Combine(dlg.SelectedPath, "SideDockWhiteboard");
    }

    async void Install_Click(object sender, RoutedEventArgs e)
    {
        if (_installing) return;
        string err = InstallerCore.ValidateDir(PathBox.Text);
        if (err.Length > 0) { MessageBox.Show(this, err, "蓝小板独立白板", MessageBoxButton.OK, MessageBoxImage.Information); return; }
        _dir = System.IO.Path.GetFullPath(PathBox.Text.Trim().Trim('"')).TrimEnd('\\');
        _installing = true;
        InstallBtn.IsEnabled = false; CloseBtn.IsEnabled = false;
        bool desktop = DesktopChk.IsChecked == true, autoStart = AutoStartChk.IsChecked == true;
        OptionsPanel.Visibility = Visibility.Collapsed; IntroHead.Visibility = Visibility.Collapsed;
        ProgressPanel.Visibility = Visibility.Visible;
        Reveal(ProgressPanel);
        var progress = new Progress<InstallProgress>(p =>
        {
            Bar.Value = p.Percent; PercentText.Text = p.Percent + "%"; StepText.Text = p.Text;
        });
        try
        {
            await InstallerCore.InstallAsync(_dir, desktop, autoStart, false, progress);
            _installed = true; _installing = false;
            CloseBtn.IsEnabled = true;
            ProgressPanel.Visibility = Visibility.Collapsed;
            DoneSub.Text = "已安装到 " + _dir + "\n第一次打开可以跟着自己的节奏走一遍引导；想直接开始画，也可以跳过。";
            Reveal(DonePanel, 22);
            var ease = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = .35 };
            DoneScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(560)) { EasingFunction = ease });
            DoneScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(560)) { EasingFunction = ease });
            GuideBtn.Focus();
        }
        catch (Exception ex)
        {
            _installing = false; CloseBtn.IsEnabled = true; InstallBtn.IsEnabled = true;
            ProgressPanel.Visibility = Visibility.Collapsed; IntroHead.Visibility = Visibility.Visible; OptionsPanel.Visibility = Visibility.Visible;
            Reveal(OptionsPanel);
            InstallerCore.Log("UI 安装失败：" + ex);
            MessageBox.Show(this, "安装没有完成。\n\n" + ex.Message + "\n\n正式蓝小板和原有数据没有受到影响。", "蓝小板独立白板", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    void Guide_Click(object sender, RoutedEventArgs e) => FinishLaunch(true);
    void Skip_Click(object sender, RoutedEventArgs e) => FinishLaunch(false);

    void FinishLaunch(bool guide)
    {
        if (!_installed) return;
        try
        {
            InstallerCore.Launch(_dir, guide, AutoStartChk.IsChecked == true);
            Close();
        }
        catch (Exception ex) { MessageBox.Show(this, "白板已经安装成功，但启动失败：\n" + ex.Message + "\n\n可以从桌面图标手动打开。", "蓝小板独立白板", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    void Close_Click(object sender, RoutedEventArgs e) { if (_installing) return; Close(); }
    void SetupWindow_Closing(object sender, CancelEventArgs e)
    {
        if (_installing) { e.Cancel = true; return; }
    }
}
