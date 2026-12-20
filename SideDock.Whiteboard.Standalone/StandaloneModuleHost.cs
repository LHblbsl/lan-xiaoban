using System.IO;
using System.Reflection;
using System.Runtime.Loader;

namespace SideDock.Whiteboard.Standalone;

/// <summary>供后续「超级蓝小板」等独立模块接入的稳定扩展点；本期不加载任何第三方模块。</summary>
public sealed class StandaloneModuleContext
{
    public string Id { get; init; } = "";
    public string Channel { get; init; } = "whiteboard-standalone";
    public string AppVersion { get; init; } = "";
    public string AppDir { get; init; } = "";
    public string DataDir { get; init; } = "";
    public Action<string> Log { get; init; } = _ => { };
    /// <summary>模块可请求打开一份 .lan；由宿主统一走文件关联同一条导入路径。</summary>
    public Action<string> OpenLan { get; init; } = _ => { };
    public event Action<string>? LanOpened;
    internal void RaiseLanOpened(string path) { try { LanOpened?.Invoke(path); } catch { } }
}

public interface IWhiteboardStandaloneModule
{
    string Id { get; }
    void Initialize(StandaloneModuleContext context);
    void Shutdown();
}

public static class StandaloneModuleHost
{
    static readonly List<(IWhiteboardStandaloneModule Module, StandaloneModuleContext Context)> Loaded = new();
    public static IReadOnlyList<(IWhiteboardStandaloneModule Module, StandaloneModuleContext Context)> Modules => Loaded;

    public static void Initialize()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "Modules");
        if (!Directory.Exists(dir)) return;
        foreach (string file in Directory.GetFiles(dir, "*.dll"))
        {
            try
            {
                var asm = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.GetFullPath(file));
                foreach (var type in asm.GetTypes().Where(t => !t.IsAbstract && typeof(IWhiteboardStandaloneModule).IsAssignableFrom(t)))
                {
                    if (Activator.CreateInstance(type) is not IWhiteboardStandaloneModule mod) continue;
                    var ctx = new StandaloneModuleContext
                    {
                        Id = mod.Id, AppVersion = SideDock.Cloud.AppVersion.Current, AppDir = AppContext.BaseDirectory,
                        DataDir = App.DataRoot, Log = App.Log, OpenLan = p => App.Current?.Dispatcher.BeginInvoke(new Action(() => ((App)App.Current).OpenLanFromModule(p)))
                    };
                    mod.Initialize(ctx);
                    Loaded.Add((mod, ctx));
                    App.Log("模块已加载：" + mod.Id + " / " + file);
                }
            }
            catch (Exception ex) { App.Log("加载模块失败：" + file + " / " + ex.Message); }
        }
    }

    public static void NotifyLanOpened(string path)
    {
        foreach (var item in Loaded) item.Context.RaiseLanOpened(path);
    }

    public static void Shutdown()
    {
        foreach (var item in Loaded) { try { item.Module.Shutdown(); } catch { } }
        Loaded.Clear();
    }
}
