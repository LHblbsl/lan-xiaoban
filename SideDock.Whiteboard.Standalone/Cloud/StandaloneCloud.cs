using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using Microsoft.Win32;
using AppVersion = SideDock.Cloud.AppVersion;

namespace SideDock.Whiteboard.Standalone.Cloud;

public sealed class WbCloudConfig
{
    public string ApiBase { get; set; } = "https://late-possum-d6g74tum9310c6cd3-1338053065.ap-shanghai.app.tcloudbase.com/whiteboard";
    public string ClientToken { get; set; } = "wb_client_20261220_7d3b6e55c9aa4e21";
    public bool Enabled { get; set; } = true;
    public bool AutoCheckUpdates { get; set; } = true;
}

public sealed class WbFeedbackImage
{
    public string Name { get; set; } = "screenshot.jpg";
    public string Mime { get; set; } = "image/jpeg";
    public string Data { get; set; } = "";
    public int Bytes { get; set; }
}

public sealed class WbFeedbackAudio
{
    public string Name { get; set; } = "voice.wav";
    public string Mime { get; set; } = "audio/wav";
    public string Data { get; set; } = "";
    public int Bytes { get; set; }
    public int Seconds { get; set; }
}

public sealed class WbFeedbackReport
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Kind { get; set; } = "feedback";
    public string Text { get; set; } = "";
    public string? Contact { get; set; }
    public string AppVersion { get; set; } = "";
    public string At { get; set; } = DateTime.UtcNow.ToString("o");
    public List<WbFeedbackImage>? Images { get; set; }
    public WbFeedbackAudio? Audio { get; set; }
}

public sealed class WbReply
{
    public string Id { get; set; } = "";
    public string? FeedbackId { get; set; }
    public string Text { get; set; } = "";
    public string At { get; set; } = "";
    public string Visibility { get; set; } = "private";
    public string Display => (At.Length > 7 ? At + "  " : "") + Text;
}

public sealed class WbChatMessage
{
    public string Id { get; set; } = "";
    public string Text { get; set; } = "";
    public string At { get; set; } = "";
    public string Visibility { get; set; } = "private";
    public string DisplayName { get; set; } = "用户";
    public bool Mine { get; set; }
    public bool Deleted { get; set; }
    public bool IsAnnouncement { get; set; }
    public string Title { get; set; } = "";
    public string Display => (IsAnnouncement ? "【公告】" + Title + "\n" : DisplayName + " · " + LocalTime + "\n") + (Deleted ? "（已删除）" : Text);
    public string LocalTime
    {
        get
        {
            if (DateTime.TryParse(At, out var d)) return d.ToLocalTime().ToString("MM-dd HH:mm");
            return At;
        }
    }
}

public sealed class WbAnnouncement
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Body { get; set; } = "";
    public string At { get; set; } = "";
    public bool Pinned { get; set; }
}

public sealed class WbFeedbackItem
{
    public string Id { get; set; } = "";
    public string Kind { get; set; } = "feedback";
    public string Text { get; set; } = "";
    public string At { get; set; } = "";
    public string Status { get; set; } = "new";
    public string Visibility { get; set; } = "private";
    public int ImageCount { get; set; }
    public bool HasAudio { get; set; }
    public List<WbReply> Replies { get; set; } = new();
}

public sealed class WbSyncSettings
{
    public bool CommunityDefaultPublic { get; set; }
    public bool CommunityEnabled { get; set; } = true;
    public int ChatPerHour { get; set; } = 3;
    public int ChatPerDay { get; set; } = 30;
    public int FeedbackPerDay { get; set; } = 3;
}

public sealed class WbRejected
{
    public string Id { get; set; } = "";
    public string Why { get; set; } = "";
}

public sealed class WbSyncResult
{
    public bool Ok { get; set; }
    public bool Submitted { get; set; }
    public string? Error { get; set; }
    public List<string> Saved { get; set; } = new();
    public List<WbRejected> Rejected { get; set; } = new();
    public List<WbReply> Items { get; set; } = new();
    public List<WbFeedbackItem> Feedback { get; set; } = new();
    public List<WbChatMessage> Messages { get; set; } = new();
    public List<WbAnnouncement> Announcements { get; set; } = new();
    public WbSyncSettings Settings { get; set; } = new();
    public int NormalLeft { get; set; } = -1;
}

public sealed class WbRelease
{
    public string Version { get; set; } = "";
    public string Url { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public long Size { get; set; }
    public string Notes { get; set; } = "";
}

public sealed class WbCache
{
    public DateTime LastSyncUtc { get; set; }
    public List<WbReply> Replies { get; set; } = new();
    public List<WbFeedbackItem> Feedback { get; set; } = new();
    public List<WbChatMessage> Messages { get; set; } = new();
    public List<WbAnnouncement> Announcements { get; set; } = new();
    public WbSyncSettings Settings { get; set; } = new();
    public WbRelease? LatestRelease { get; set; }
}

/// <summary>
/// 独立白板自己的云端通道。仅使用 wb_* 数据表与独立口令；
/// 设备标识由本机随机安装 ID + 硬件摘要组成，两台镜像完全相同的电脑也不会合并成一台。
/// </summary>
public static class StandaloneCloud
{
    public const int MaxImages = 3;
    public const int MaxEachImageBytes = 500 * 1024;
    public const int MaxTotalImageBytes = 1024 * 1024;
    public const int MaxAudioBytes = 1_280 * 1024;
    static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web)
    { WriteIndented = false, PropertyNameCaseInsensitive = true };
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(35) };
    static readonly HttpClient DownloadHttp = new() { Timeout = TimeSpan.FromMinutes(30) };
    static readonly SemaphoreSlim SyncGate = new(1, 1);
    static WbCloudConfig? _config;
    static WbCache _cache = new();
    static (string Id, Dictionary<string, object?> Info)? _device;

    public static event Action? Synced;
    public static string DataRoot => Environment.GetEnvironmentVariable("SIDEBOARD_DATA_DIR")
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SideDockWhiteboard");

    public static WbCloudConfig Config => _config ??= LoadConfig();
    public static WbCache Cache => _cache;
    static (string Id, Dictionary<string, object?> Info) Device => _device ??= BuildDevice();
    public static string DeviceId => Device.Id;
    public static IReadOnlyDictionary<string, object?> DeviceInfo => Device.Info;
    public static string QueueDir => Path.Combine(DataRoot, "feedback-queue");

    static WbCloudConfig LoadConfig()
    {
        var cfg = new WbCloudConfig();
        try
        {
            string f = Path.Combine(DataRoot, "cloud-whiteboard.json");
            if (!File.Exists(f))
            {
                Directory.CreateDirectory(DataRoot);
                File.WriteAllText(f, JsonSerializer.Serialize(cfg, JsonOpts), new UTF8Encoding(false));
            }
            else
            {
                var custom = JsonSerializer.Deserialize<WbCloudConfig>(File.ReadAllText(f), JsonOpts);
                if (custom != null) return custom;
            }
        }
        catch { }
        return cfg;
    }

    public static void SaveAutoUpdate(bool enabled)
    {
        Config.AutoCheckUpdates = enabled;
        try
        {
            Directory.CreateDirectory(DataRoot);
            File.WriteAllText(Path.Combine(DataRoot, "cloud-whiteboard.json"), JsonSerializer.Serialize(Config, JsonOpts), new UTF8Encoding(false));
        }
        catch { }
    }

    public static void Start()
    {
        LoadCache();
        _ = Task.Run(async () =>
        {
            while (true)
            {
                try
                {
                    await SyncAsync().ConfigureAwait(false);
                    if (Config.AutoCheckUpdates) await CheckForUpdateAsync(false).ConfigureAwait(false);
                }
                catch (Exception ex) { App.Log("后台同步失败: " + ex.Message); }
                await Task.Delay(TimeSpan.FromHours(6)).ConfigureAwait(false);
            }
        });
    }

    static void LoadCache()
    {
        try
        {
            string f = Path.Combine(DataRoot, "whiteboard-cache.json");
            if (File.Exists(f))
                _cache = JsonSerializer.Deserialize<WbCache>(File.ReadAllText(f), JsonOpts) ?? new();
        }
        catch { _cache = new(); }
    }

    static void SaveCache()
    {
        try
        {
            Directory.CreateDirectory(DataRoot);
            File.WriteAllText(Path.Combine(DataRoot, "whiteboard-cache.json"), JsonSerializer.Serialize(_cache, JsonOpts), new UTF8Encoding(false));
        }
        catch { }
    }

    static string Sha256Hex(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    static string RegistryInstallId()
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(@"Software\SideDockWhiteboard");
            string id = k?.GetValue("InstallId") as string ?? "";
            if (id.Length < 16)
            {
                id = Guid.NewGuid().ToString("N");
                k?.SetValue("InstallId", id, RegistryValueKind.String);
            }
            return id;
        }
        catch { return "ephemeral-" + Environment.MachineName + "-" + Environment.UserName; }
    }

    static string HardwareDigest()
    {
        var sb = new StringBuilder();
        void Add(string? v) { if (!string.IsNullOrWhiteSpace(v)) sb.Append(v!.Trim()).Append('|'); }
        try { Add(Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Cryptography", "MachineGuid", "") as string); } catch { }
        try { Add(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "BaseBoardProduct", "") as string); } catch { }
        try { Add(Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName", "") as string); } catch { }
        try
        {
            using var s1 = new System.Management.ManagementObjectSearcher("SELECT UUID FROM Win32_ComputerSystemProduct");
            foreach (var o in s1.Get()) Add(o["UUID"]?.ToString());
            using var s2 = new System.Management.ManagementObjectSearcher("SELECT SerialNumber FROM Win32_BIOS");
            foreach (var o in s2.Get()) Add(o["SerialNumber"]?.ToString());
            using var s3 = new System.Management.ManagementObjectSearcher("SELECT SerialNumber FROM Win32_DiskDrive WHERE Index=0");
            foreach (var o in s3.Get()) Add(o["SerialNumber"]?.ToString());
        }
        catch { }
        Add(Environment.MachineName);
        Add(Environment.ProcessorCount.ToString());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..24].ToLowerInvariant();
    }

    static string RegStr(string path, string name)
    {
        try { return (Registry.LocalMachine.OpenSubKey(path)?.GetValue(name) as string)?.Trim() ?? ""; }
        catch { return ""; }
    }

    static int TotalRamMb()
    {
        try
        {
            var st = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            return GlobalMemoryStatusEx(ref st) ? (int)(st.ullTotalPhys / 1048576) : 0;
        }
        catch { return 0; }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }
    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    static string GpuName()
    {
        try
        {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Video");
            if (k != null)
                foreach (var sub in k.GetSubKeyNames())
                {
                    string name = k.OpenSubKey(sub + @"\0000")?.GetValue("DriverDesc") as string ?? "";
                    if (name.Length > 0) return name.Trim();
                }
        }
        catch { }
        return "";
    }

    static (string Id, Dictionary<string, object?> Info) BuildDevice()
    {
        string installId = RegistryInstallId();
        string hardware = HardwareDigest();
        string id = "WB-" + Sha256Hex(installId + "|" + hardware)[..24];
        var info = DeviceInfoStore(id, hardware);
        return (id, info);
    }

    static Dictionary<string, object?> DeviceInfoStore(string id, string hardware)
    {
        string first = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        int sessions = 1;
        try
        {
            string f = Path.Combine(DataRoot, "device.json");
            if (File.Exists(f))
            {
                using var old = JsonDocument.Parse(File.ReadAllText(f));
                if (old.RootElement.TryGetProperty("firstSeen", out var fs)) first = fs.GetString() ?? first;
                if (old.RootElement.TryGetProperty("sessionCount", out var sc) && sc.TryGetInt32(out var n)) sessions = n + 1;
            }
            Directory.CreateDirectory(DataRoot);
            File.WriteAllText(f, JsonSerializer.Serialize(new { firstSeen = first, sessionCount = sessions, fingerprint = id }, JsonOpts), new UTF8Encoding(false));
        }
        catch { }
        string screen = "";
        try
        {
            var screens = System.Windows.Forms.Screen.AllScreens;
            screen = string.Join(";", screens.Select(s => $"{s.Bounds.Width}x{s.Bounds.Height}@{s.Bounds.X},{s.Bounds.Y}"));
        }
        catch { }
        double scale = 1, opacity = 1;
        try { scale = AppSettings.ToolbarScale; opacity = AppSettings.ToolbarOpacity; } catch { }
        return new Dictionary<string, object?>
        {
            ["fingerprint"] = id, ["hardwareId"] = "HW-" + hardware,
            ["model"] = RegStr(@"HARDWARE\DESCRIPTION\System\BIOS", "SystemProductName"),
            ["machine"] = Environment.MachineName, ["user"] = Environment.UserName,
            ["os"] = RuntimeInformation.OSDescription, ["osBuild"] = Environment.OSVersion.Version.Build.ToString(),
            ["arch"] = RuntimeInformation.OSArchitecture.ToString(), ["runtime"] = Environment.Version.ToString(),
            ["cpu"] = RegStr(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString"),
            ["cpuCount"] = Environment.ProcessorCount, ["ramMb"] = TotalRamMb(), ["gpu"] = GpuName(),
            ["screen"] = screen, ["culture"] = System.Globalization.CultureInfo.InstalledUICulture.Name,
            ["timezone"] = TimeZoneInfo.Local.Id, ["appVersion"] = AppVersion.Current,
            ["channel"] = "whiteboard-standalone", ["installDir"] = AppContext.BaseDirectory,
            ["firstSeen"] = first, ["sessionCount"] = sessions,
            ["config"] = new Dictionary<string, object?>
            {
                ["startWithWindows"] = AppSettings.StartWithWindows,
                ["toolbarScale"] = Math.Round(scale, 2), ["toolbarOpacity"] = Math.Round(opacity, 2),
                ["boardColor"] = $"#{AppSettings.BoardColor.R:X2}{AppSettings.BoardColor.G:X2}{AppSettings.BoardColor.B:X2}"
            }
        };
    }

    static async Task<JsonDocument?> PostAsync(string action, Dictionary<string, object?> payload, CancellationToken ct)
    {
        if (!Config.Enabled) return null;
        payload["a"] = action;
        string json = JsonSerializer.Serialize(payload, JsonOpts);
        using var req = new HttpRequestMessage(HttpMethod.Post, Config.ApiBase.TrimEnd('/'));
        req.Headers.Add("X-WB-Token", Config.ClientToken);
        req.Content = new StringContent(json, Encoding.UTF8, "application/json");
        using var resp = await Http.SendAsync(req, ct).ConfigureAwait(false);
        string body = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new InvalidOperationException("HTTP " + (int)resp.StatusCode + " " + Truncate(body, 140));
        if (body.Length > 8 * 1024 * 1024) throw new InvalidDataException("server response too large");
        return JsonDocument.Parse(body);
    }

    static string Truncate(string s, int n) => s.Length <= n ? s : s[..n];
    public static List<WbFeedbackReport> Pending()
    {
        var list = new List<WbFeedbackReport>();
        try
        {
            if (!Directory.Exists(QueueDir)) return list;
            foreach (var f in Directory.GetFiles(QueueDir, "*.json").OrderBy(x => x))
            {
                try
                {
                    var p = JsonSerializer.Deserialize<WbFeedbackReport>(File.ReadAllText(f), JsonOpts);
                    if (p != null) list.Add(p);
                }
                catch { }
            }
        }
        catch { }
        return list;
    }

    static string QueueFile(string id) => Path.Combine(QueueDir, id + ".json");

    static bool RejectKeepsQueued(string why) => why is "quota" or "ip_quota";

    public static async Task<WbSyncResult> SubmitFeedbackAsync(string text, string? contact, IEnumerable<WbFeedbackImage> images, WbFeedbackAudio? audio, CancellationToken ct = default)
    {
        var r = new WbFeedbackReport
        {
            Text = (text ?? "").Trim(), Contact = string.IsNullOrWhiteSpace(contact) ? null : contact.Trim(),
            Images = images.Take(MaxImages).ToList(), Audio = audio, AppVersion = AppVersion.Current
        };
        if (r.Images.Count == 0) r.Images = null;
        Directory.CreateDirectory(QueueDir);
        File.WriteAllText(QueueFile(r.Id), JsonSerializer.Serialize(r, JsonOpts), new UTF8Encoding(false));
        var result = await SyncAsync(ct).ConfigureAwait(false);
        result.Submitted = result.Saved.Contains(r.Id);
        if (!result.Submitted && string.IsNullOrEmpty(result.Error) && result.Ok)
        {
            var rej = result.Rejected.FirstOrDefault(x => x.Id == r.Id);
            result.Error = rej != null && !RejectKeepsQueued(rej.Why)
                ? "反馈未通过云端校验（" + rej.Why + "），附件或内容可能超出限制。"
                : "今日反馈次数已用完，或附件超过云端限制；内容已保存在本机，明天可自动补发。";
        }
        return result;
    }

    public static async Task<WbSyncResult> SyncAsync(CancellationToken ct = default)
    {
        var result = new WbSyncResult();
        if (!Config.Enabled) { result.Error = "云端通道未启用"; return result; }
        if (!await SyncGate.WaitAsync(0, ct).ConfigureAwait(false)) { result.Error = "正在同步，请稍候"; return result; }
        try
        {
            // 云端单次请求体上限 5.5MB；按体积分批上传待发反馈，避免积压多条时整批 413。
            const int maxBatchReports = 6;
            const long maxBatchBytes = 4L * 1024 * 1024;
            bool everOk = false;
            for (int round = 0; round < 50; round++)
            {
                var pending = Pending();
                var batch = new List<WbFeedbackReport>();
                long batchBytes = 2048;
                foreach (var rep in pending)
                {
                    if (batch.Count >= maxBatchReports) break;
                    long size = JsonSerializer.SerializeToUtf8Bytes(rep, JsonOpts).Length;
                    if (batch.Count > 0 && batchBytes + size > maxBatchBytes) break;
                    batch.Add(rep);
                    batchBytes += size;
                }
                WbSyncResult one;
                try
                {
                    var payload = new Dictionary<string, object?>
                    {
                        ["fp"] = DeviceId, ["hardwareId"] = "HW-" + HardwareDigest(), ["info"] = DeviceInfo,
                        ["reports"] = batch
                    };
                    using var doc = await PostAsync("sync", payload, ct).ConfigureAwait(false);
                    if (doc == null) return result;
                    var root = doc.RootElement;
                    bool ok = root.TryGetProperty("ok", out var okp) && okp.ValueKind == JsonValueKind.True;
                    if (!ok)
                    {
                        result.Error = root.TryGetProperty("error", out var ep) ? ep.GetString() ?? "服务器拒绝请求" : "服务器拒绝请求";
                        break;
                    }
                    one = JsonSerializer.Deserialize<WbSyncResult>(root.GetRawText(), JsonOpts) ?? new WbSyncResult();
                }
                catch (Exception ex)
                {
                    result.Error = ex is TaskCanceledException ? "连接云端超时，请稍后再试" : ex.Message;
                    App.Log("同步失败: " + ex.Message);
                    break;
                }
                everOk = true;
                result.Rejected.AddRange(one.Rejected);
                result.Items = one.Items;
                result.Feedback = one.Feedback;
                result.Messages = one.Messages;
                result.Announcements = one.Announcements;
                result.Settings = one.Settings;
                result.NormalLeft = one.NormalLeft;
                result.Saved.AddRange(one.Saved);
                foreach (var id in one.Saved) { try { File.Delete(QueueFile(id)); } catch { } }
                bool keepQueued = false;
                foreach (var rej in one.Rejected)
                {
                    if (RejectKeepsQueued(rej.Why)) { keepQueued = true; continue; }
                    if (!string.IsNullOrEmpty(rej.Id)) { try { File.Delete(QueueFile(rej.Id)); } catch { } }
                }
                if (batch.Count == 0 || keepQueued) break;
                if (one.Saved.Count == 0 && one.Rejected.Count == 0) break;
            }
            if (!everOk) return result;
            result.Ok = string.IsNullOrEmpty(result.Error);
            _cache.LastSyncUtc = DateTime.UtcNow;
            _cache.Replies = result.Items;
            _cache.Feedback = result.Feedback;
            _cache.Messages = result.Messages;
            _cache.Announcements = result.Announcements;
            _cache.Settings = result.Settings;
            SaveCache();
            Synced?.Invoke();
            return result;
        }
        finally { SyncGate.Release(); }
    }

    public static async Task<(bool Ok, string Message, WbChatMessage? Item)> PostCommunityAsync(string text, CancellationToken ct = default)
    {
        try
        {
            using var doc = await PostAsync("community.post", new Dictionary<string, object?>
            {
                ["fp"] = DeviceId, ["hardwareId"] = "HW-" + HardwareDigest(), ["info"] = DeviceInfo, ["text"] = (text ?? "").Trim()
            }, ct).ConfigureAwait(false);
            if (doc == null) return (false, "云端通道未启用", null);
            var r = doc.RootElement;
            bool ok = r.TryGetProperty("ok", out var okp) && okp.ValueKind == JsonValueKind.True;
            string msg = r.TryGetProperty("message", out var mp) ? mp.GetString() ?? "" : (ok ? "已发送" : "发送失败");
            WbChatMessage? item = null;
            if (r.TryGetProperty("item", out var it)) item = JsonSerializer.Deserialize<WbChatMessage>(it.GetRawText(), JsonOpts);
            return (ok, msg, item);
        }
        catch (Exception ex) { return (false, ex.Message, null); }
    }

    public static async Task<WbRelease?> CheckForUpdateAsync(bool manual, CancellationToken ct = default)
    {
        try
        {
            using var doc = await PostAsync("update.check", new Dictionary<string, object?>
            { ["fp"] = DeviceId, ["version"] = AppVersion.Current, ["channel"] = "standalone" }, ct).ConfigureAwait(false);
            if (doc == null) return null;
            var root = doc.RootElement;
            if (!root.TryGetProperty("ok", out var okp) || okp.ValueKind != JsonValueKind.True)
                throw new InvalidOperationException(root.TryGetProperty("error", out var ep) ? ep.GetString() : "检查失败");
            if (!root.TryGetProperty("release", out var rel) || rel.ValueKind == JsonValueKind.Null)
            {
                // 服务端已没有更新的版本（例如被下架或停用）：清掉本地旧提示，避免反复弹升级。
                if (_cache.LatestRelease != null) { _cache.LatestRelease = null; SaveCache(); }
                return null;
            }
            var release = JsonSerializer.Deserialize<WbRelease>(rel.GetRawText(), JsonOpts);
            if (release == null) return null;
            _cache.LatestRelease = release;
            SaveCache();
            return release;
        }
        catch (Exception ex) { App.Log("检查更新失败: " + ex.Message); if (manual) throw; return null; }
    }

    public static async Task<string?> DownloadUpdateAsync(WbRelease release, IProgress<int>? progress = null, CancellationToken ct = default)
    {
        if (release.Url.Length < 10 || release.Sha256.Length != 64) return null;
        string dir = Path.Combine(DataRoot, "updates");
        Directory.CreateDirectory(dir);
        string target = Path.Combine(dir, "SideDockWhiteboardSetup-" + release.Version + ".exe");
        string part = target + ".part";
        try
        {
            using var resp = await DownloadHttp.GetAsync(release.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            if (resp.Content.Headers.ContentLength is long clen && clen > 600L * 1024 * 1024) throw new InvalidDataException("安装包异常大");
            await using var input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
            byte[] buf = new byte[81920]; long total = 0; int last = -1, n;
            while ((n = await input.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                total += n;
                if (total > 600L * 1024 * 1024) throw new InvalidDataException("安装包超过大小上限");
                await output.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                if (release.Size > 0)
                {
                    int p = (int)Math.Min(100, total * 100 / release.Size);
                    if (p != last) { last = p; progress?.Report(p); }
                }
            }
            await output.FlushAsync(ct).ConfigureAwait(false);
            }
            string hash;
            using (var fs = File.OpenRead(part))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false)).ToLowerInvariant();
            if (!hash.Equals(release.Sha256.ToLowerInvariant(), StringComparison.Ordinal))
                throw new InvalidDataException("更新包 SHA256 校验失败");
            if (File.Exists(target)) File.Delete(target);
            File.Move(part, target);
            return target;
        }
        catch (Exception ex)
        {
            App.Log("下载更新失败: " + ex.Message);
            try { if (File.Exists(part)) File.Delete(part); } catch { }
            return null;
        }
    }

    public static void LaunchInstaller(string installer)
    {
        // 安装器清单是 requireAdministrator：必须经 ShellExecute 启动才能触发 UAC 提权，
        // 否则 CreateProcess 直接以 Win32Exception 740（需要提升）失败。
        Process.Start(new ProcessStartInfo(installer, $"--silent --dir \"{AppContext.BaseDirectory.TrimEnd('\\')}\"")
        {
            UseShellExecute = true
        })?.Dispose();
        App.ExitApp();
    }
}
