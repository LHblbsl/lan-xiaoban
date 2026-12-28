using System.Collections.ObjectModel;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using SideDock.Whiteboard.Standalone.Cloud;

namespace SideDock.Whiteboard.Standalone;

public partial class FeedbackWindow : Window
{
    readonly List<WbFeedbackImage> _images = new();
    readonly ObservableCollection<WbChatMessage> _messages = new();
    VoiceRecorder? _recorder;
    WbFeedbackAudio? _audio;
    readonly DispatcherTimer _recordTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    bool _refreshing;
    bool _sending;

    public FeedbackWindow(string tab = "feedback")
    {
        InitializeComponent();
        FingerprintText.Text = StandaloneCloud.DeviceId;
        CommunityList.ItemsSource = _messages;
        _recordTimer.Tick += (_, _) =>
        {
            if (_recorder == null) return;
            RecordTimeText.Text = $"● {_recorder.Seconds:00} / {VoiceRecorder.MaxSeconds:00} 秒";
        };
        _recordTimer.Start();
        _refreshTimer.Tick += async (_, _) => await RefreshAsync(false);
        StandaloneCloud.Synced += OnCloudSynced;
        Loaded += async (_, _) =>
        {
            Tabs.SelectedIndex = tab == "community" ? 1 : 0;
            RenderAll();
            _refreshTimer.Start();
            await RefreshAsync(false);
        };
        Closed += (_, _) =>
        {
            _refreshTimer.Stop(); _recordTimer.Stop();
            StandaloneCloud.Synced -= OnCloudSynced;
            StopRecording();
            _recorder?.Dispose();
        };
    }

    void OnCloudSynced()
    {
        if (!IsLoaded) return;
        Dispatcher.BeginInvoke(new Action(() => { RenderAll(); UpdateSyncStatus("已同步"); }));
    }

    async Task RefreshAsync(bool showBusy)
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            if (showBusy) UpdateSyncStatus("正在同步…");
            var r = await StandaloneCloud.SyncAsync();
            if (r.Ok)
            {
                UpdateSyncStatus("设备配置已上传 · " + DateTime.Now.ToString("HH:mm"));
                QuotaText.Text = r.NormalLeft >= 0 ? $"今日还可发 {r.NormalLeft} 条反馈" : "";
            }
            else UpdateSyncStatus(string.IsNullOrWhiteSpace(r.Error) ? "离线，稍后自动重试" : r.Error!);
            RenderAll();
        }
        finally { _refreshing = false; }
    }

    void UpdateSyncStatus(string text) => SyncStatusText.Text = text;

    void RenderAll()
    {
        RenderShots();
        RenderHistory();
        RenderCommunity();
        var s = StandaloneCloud.Cache.Settings;
        CommunityInput.IsEnabled = CommunitySendBtn.IsEnabled = s.CommunityEnabled;
        CommunityNotice.Text = !s.CommunityEnabled
            ? "社区暂时关闭，仍可在「用户反馈」里给我们留言。"
            : (s.CommunityDefaultPublic
                ? $"发言会直接公开给所有白板用户。每小时最多 {s.ChatPerHour} 条、每天最多 {s.ChatPerDay} 条，请友善交流。"
                : $"默认不公开：你发的消息先由管理员查看，管理员可选择公开或删除。每小时最多 {s.ChatPerHour} 条、每天最多 {s.ChatPerDay} 条。");
        PlayBtn.Visibility = _audio == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void RenderHistory()
    {
        var rows = new List<string>();
        foreach (var f in StandaloneCloud.Cache.Feedback.OrderByDescending(x => x.At))
        {
            string media = (f.ImageCount > 0 ? $" · {f.ImageCount} 张截图" : "") + (f.HasAudio ? " · 录音" : "");
            rows.Add($"[{f.Status}] {Local(f.At)}  我：{f.Text}{media}");
            foreach (var r in f.Replies.OrderBy(x => x.At)) rows.Add("    ↳ 回复：" + r.Text);
        }
        foreach (var r in StandaloneCloud.Cache.Replies.Where(x => string.IsNullOrEmpty(x.FeedbackId)).OrderByDescending(x => x.At))
            rows.Add($"[公告回复] {Local(r.At)}  {r.Text}");
        if (rows.Count == 0) rows.Add("还没有反馈。发一条试试，管理员回复后会显示在这里。");
        HistoryList.ItemsSource = rows;
    }

    static string Local(string at)
    {
        if (DateTime.TryParse(at, out var d)) return d.ToLocalTime().ToString("MM-dd HH:mm");
        return at;
    }

    void RenderCommunity()
    {
        _messages.Clear();
        foreach (var a in StandaloneCloud.Cache.Announcements.OrderByDescending(x => x.Pinned).ThenByDescending(x => x.At))
            _messages.Add(new WbChatMessage { Id = a.Id, Title = a.Title, Text = a.Body, At = a.At, IsAnnouncement = true, DisplayName = "蓝小板" });
        foreach (var m in StandaloneCloud.Cache.Messages.OrderBy(x => x.At))
            _messages.Add(m);
        if (_messages.Count == 0)
            _messages.Add(new WbChatMessage { Text = "社区里还没有消息。", At = "", DisplayName = "系统" });
    }

    void RenderShots()
    {
        ShotPanel.Children.Clear();
        foreach (var img in _images.ToList())
        {
            try
            {
                byte[] data = Convert.FromBase64String(img.Data);
                var bmp = new BitmapImage();
                bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.DecodePixelWidth = 96; bmp.StreamSource = new MemoryStream(data); bmp.EndInit(); bmp.Freeze();
                var border = new Border
                {
                    Width = 104, Height = 76, Margin = new Thickness(0, 0, 8, 8), CornerRadius = new CornerRadius(7),
                    Background = new SolidColorBrush(Color.FromRgb(242, 244, 248)), ClipToBounds = true
                };
                var image = new Image { Source = bmp, Stretch = Stretch.UniformToFill, ToolTip = $"{img.Name} · {img.Bytes / 1024}KB" };
                border.Child = image;
                ShotPanel.Children.Add(border);
            }
            catch { }
        }
        if (_audio != null)
            ShotPanel.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(7), Background = new SolidColorBrush(Color.FromRgb(255, 244, 235)),
                Padding = new Thickness(12, 9, 12, 9), Margin = new Thickness(0, 0, 8, 8),
                Child = new TextBlock { Text = $"🎙 已录音 {_audio.Seconds} 秒 · {_audio.Bytes / 1024} KB", Foreground = new SolidColorBrush(Color.FromRgb(150, 72, 30)) }
            });
        PlayBtn.Visibility = _audio == null ? Visibility.Collapsed : Visibility.Visible;
    }

    static byte[]? EncodeJpeg(BitmapSource source, double maxSide, int quality)
    {
        double scale = Math.Min(1.0, maxSide / Math.Max(source.PixelWidth, source.PixelHeight));
        BitmapSource scaled = source;
        if (scale < 0.999)
        {
            var tb = new TransformedBitmap(source, new ScaleTransform(scale, scale));
            tb.Freeze(); scaled = tb;
        }
        var enc = new JpegBitmapEncoder { QualityLevel = quality };
        enc.Frames.Add(BitmapFrame.Create(scaled));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    byte[]? Compress(BitmapSource src)
    {
        foreach (var (side, q) in new[] { (1400.0, 80), (1100.0, 72), (900.0, 64), (700.0, 55) })
        {
            var b = EncodeJpeg(src, side, q);
            if (b != null && b.Length <= StandaloneCloud.MaxEachImageBytes) return b;
        }
        return null;
    }

    int ImageBytes() => _images.Sum(x => x.Bytes);

    void AddImage(BitmapSource source, string name)
    {
        if (_images.Count >= StandaloneCloud.MaxImages) { SetStatus("最多附加 3 张截图。", true); return; }
        var b = Compress(source);
        if (b == null) { SetStatus("这张图片压缩后仍超过单张 500KB，未添加。", true); return; }
        if (ImageBytes() + b.Length > StandaloneCloud.MaxTotalImageBytes) { SetStatus("截图合计不能超过 1MB，请减少一张或换小一点的图。", true); return; }
        _images.Add(new WbFeedbackImage { Name = name, Data = Convert.ToBase64String(b), Bytes = b.Length });
        SetStatus($"已添加截图（共 {_images.Count} 张，{Math.Max(1, ImageBytes() / 1024)} KB）。", false);
        RenderShots();
    }

    static BitmapSource? LoadImageFile(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames[0];
            frame.Freeze();
            return frame;
        }
        catch { return null; }
    }

    void AddScreenshot_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Title = "选择反馈截图", Multiselect = true, Filter = "图片|*.png;*.jpg;*.jpeg;*.bmp;*.webp" };
        if (dlg.ShowDialog(this) != true) return;
        foreach (var f in dlg.FileNames)
        {
            var bmp = LoadImageFile(f);
            if (bmp == null) { SetStatus("无法读取图片：" + Path.GetFileName(f), true); continue; }
            AddImage(bmp, Path.GetFileName(f));
        }
    }

    void PasteScreenshot()
    {
        try
        {
            if (!Clipboard.ContainsImage()) { SetStatus("剪贴板里没有图片。可以先用截图工具截图，再回到这里按 Ctrl+V。", true); return; }
            var bmp = Clipboard.GetImage();
            if (bmp == null) return;
            AddImage(bmp, "剪贴板截图-" + DateTime.Now.ToString("HHmmss") + ".jpg");
        }
        catch (Exception ex) { SetStatus("粘贴截图失败：" + ex.Message, true); }
    }

    void PasteScreenshot_Click(object sender, RoutedEventArgs e) => PasteScreenshot();

    void Window_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.V && (Keyboard.Modifiers & ModifierKeys.Control) != 0 && Tabs.SelectedIndex == 0 && Clipboard.ContainsImage())
        {
            PasteScreenshot();
            e.Handled = true;
        }
    }

    void Record_Click(object sender, RoutedEventArgs e)
    {
        if (_recorder?.Recording == true) { StopRecording(); return; }
        try
        {
            _recorder?.Dispose();
            _recorder = new VoiceRecorder();
            _recorder.AutoStopped += () => Dispatcher.BeginInvoke(new Action(StopRecording));
            _recorder.Start();
            RecordBtn.Content = "■ 停止录音";
            RecordTimeText.Text = "● 00 / 40 秒";
            RecordTimeText.Visibility = Visibility.Visible;
            SetStatus("正在录音，再点一次停止（最长 40 秒）。", false);
        }
        catch (Exception ex)
        {
            _recorder?.Dispose(); _recorder = null;
            SetStatus("无法开始录音，请检查麦克风：" + ex.Message, true);
        }
    }

    void StopRecording()
    {
        var rec = _recorder;
        if (rec == null) return;
        _recorder = null;
        var result = rec.Stop();
        rec.Dispose();
        RecordBtn.Content = "● 开始录音";
        RecordTimeText.Visibility = Visibility.Collapsed;
        if (result == null) { SetStatus("没有录到声音，请再试一次。", true); return; }
        var (bytes, seconds) = result.Value;
        if (bytes.Length > StandaloneCloud.MaxAudioBytes) { SetStatus("录音超过 40 秒上限，未添加。", true); return; }
        _audio = new WbFeedbackAudio { Data = Convert.ToBase64String(bytes), Bytes = bytes.Length, Seconds = seconds };
        SetStatus($"录音完成：{seconds} 秒，{bytes.Length / 1024} KB。可以点「试听」。", false);
        RenderShots();
    }

    void Play_Click(object sender, RoutedEventArgs e)
    {
        if (_audio == null) return;
        try
        {
            var ms = new MemoryStream(Convert.FromBase64String(_audio.Data));
            new SoundPlayer(ms).Play();
        }
        catch (Exception ex) { SetStatus("试听失败：" + ex.Message, true); }
    }

    void ClearAttachments_Click(object sender, RoutedEventArgs e)
    {
        _images.Clear(); _audio = null; ShotPanel.Children.Clear();
        PlayBtn.Visibility = Visibility.Collapsed;
        SetStatus("已清除截图和录音附件。", false);
    }

    void SetStatus(string text, bool error)
    {
        StatusText.Text = text;
        StatusText.Foreground = new SolidColorBrush(error ? Color.FromRgb(201, 55, 62) : Color.FromRgb(36, 125, 80));
    }

    async void Send_Click(object sender, RoutedEventArgs e)
    {
        if (_sending) return;
        string text = FeedbackText.Text.Trim();
        if (text.Length == 0 && _images.Count == 0 && _audio == null) { SetStatus("请先写点反馈，或者添加截图/录音。", true); return; }
        _sending = true; SendBtn.IsEnabled = false;
        try
        {
            if (_recorder?.Recording == true) StopRecording();
            SetStatus("正在上传反馈和附件…", false);
            var r = await StandaloneCloud.SubmitFeedbackAsync(text, null, _images.ToList(), _audio);
            if (r.Submitted)
            {
                FeedbackText.Clear(); _images.Clear(); _audio = null; RenderShots();
                SetStatus("已发送。管理员回复后，可在下方「我的反馈与回复」里查看，也会同步到云端。", false);
            }
            else SetStatus(r.Error ?? "网络暂时不可用，反馈已保存在本机，稍后会自动补发。", true);
            RenderAll();
        }
        finally { _sending = false; SendBtn.IsEnabled = true; }
    }

    async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshAsync(true);

    void CopyFingerprint_Click(object sender, RoutedEventArgs e)
    {
        try { Clipboard.SetText(StandaloneCloud.DeviceId); SetStatus("设备指纹码已复制。", false); } catch { }
    }

    void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded) return;
        RenderAll();
        _ = RefreshAsync(false);
    }

    void CommunityInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (CommunityCount != null) CommunityCount.Text = CommunityInput.Text.Length + " / 500";
    }

    async void CommunitySend_Click(object sender, RoutedEventArgs e)
    {
        string text = CommunityInput.Text.Trim();
        if (text.Length == 0) return;
        CommunitySendBtn.IsEnabled = false;
        try
        {
            var (ok, msg, _) = await StandaloneCloud.PostCommunityAsync(text);
            CommunityNotice.Text = msg;
            if (ok) { CommunityInput.Clear(); await SyncAsyncAfterPost(); }
        }
        catch (Exception ex) { CommunityNotice.Text = "发送失败：" + ex.Message; }
        finally { CommunitySendBtn.IsEnabled = StandaloneCloud.Cache.Settings.CommunityEnabled; }
    }

    async Task SyncAsyncAfterPost()
    {
        var r = await StandaloneCloud.SyncAsync();
        if (!r.Ok) CommunityNotice.Text = r.Error ?? "已发送，刷新列表失败，稍后自动重试。";
        RenderAll();
    }

    void Close_Click(object sender, RoutedEventArgs e) => Close();
}
