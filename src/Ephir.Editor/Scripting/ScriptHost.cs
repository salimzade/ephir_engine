using System.Reflection;
using System.Runtime.Loader;

namespace Ephir.Editor.Scripting;

public enum ScriptStatus { Idle, Compiling, Ready, Failed }

/// <summary>
/// Watches <c>Assets/Scripts</c>, recompiles in the background when a file changes and hands the editor a
/// fresh assembly to swap in. Failed builds keep the previous scripts running.
/// </summary>
public sealed class ScriptHost : IDisposable
{
    readonly ScriptCompiler _compiler;
    readonly FileSystemWatcher? _watcher;
    readonly TimeSpan _debounce = TimeSpan.FromMilliseconds(250);
    long _lastChangeTicks;
    volatile bool _changed;
    Task<ScriptBuild>? _task;
    ScriptBuild? _ready;
    AssemblyLoadContext? _context;
    int _generation;

    public ScriptHost(string scriptsFolder, string assetsRoot)
    {
        Directory.CreateDirectory(scriptsFolder);
        _compiler = new ScriptCompiler(scriptsFolder, assetsRoot);
        _compiler.PrepareReferences();
        _watcher = new FileSystemWatcher(scriptsFolder, "*.cs")
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
            EnableRaisingEvents = true,
        };
        FileSystemEventHandler onChange = (_, _) => MarkChanged();
        _watcher.Changed += onChange;
        _watcher.Created += onChange;
        _watcher.Deleted += onChange;
        _watcher.Renamed += (_, _) => MarkChanged();
        MarkChanged(); // first build at startup, so the editor always runs the scripts as they are on disk
        _lastChangeTicks = 0;
    }

    public string Folder => _compiler.Folder;
    public ScriptStatus Status { get; private set; }
    public ScriptBuild? LastBuild { get; private set; }
    public IReadOnlyList<ScriptMessage> Errors => LastBuild is { Success: false } b ? b.Messages.Where(m => m.IsError).ToList() : [];

    /// <summary>Full type name → source file, from the last successful build.</summary>
    public IReadOnlyDictionary<string, string> Sources { get; private set; } = new Dictionary<string, string>();

    public void MarkChanged()
    {
        Interlocked.Exchange(ref _lastChangeTicks, DateTime.UtcNow.Ticks);
        _changed = true;
    }

    /// <summary>Starts builds and collects results. Call once per frame on the main thread.</summary>
    public void Poll()
    {
        if (_task is { IsCompleted: true } done)
        {
            _task = null;
            ScriptBuild build;
            try { build = done.Result; }
            catch (Exception e)
            {
                Log.Error($"Script compiler crashed: {e.GetBaseException().Message}");
                Status = ScriptStatus.Failed;
                return;
            }
            LastBuild = build;
            Report(build);
            if (build.Success)
            {
                _ready = build;
                Sources = build.Sources;
                Status = ScriptStatus.Ready;
            }
            else Status = ScriptStatus.Failed;
        }

        if (_changed && _task is null && DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastChangeTicks) >= _debounce.Ticks)
        {
            _changed = false;
            Status = ScriptStatus.Compiling;
            _task = Task.Run(_compiler.Compile);
        }
    }

    static void Report(ScriptBuild build)
    {
        foreach (var m in build.Messages.Where(m => m.IsError).Take(30)) Log.Error(m.ToString());
        foreach (var m in build.Messages.Where(m => !m.IsError).Take(10)) Log.Warn(m.ToString());
        if (!build.Success)
        {
            int errors = build.Messages.Count(m => m.IsError);
            Log.Error($"Scripts: {errors} error{(errors == 1 ? "" : "s")}. The previous scripts keep running until they compile.");
        }
    }

    /// <summary>A successful build waiting to be swapped in.</summary>
    public bool HasPendingBuild => _ready is not null;

    /// <summary>Loads the pending build and unloads the previous one. Returns the new assembly.</summary>
    public Assembly? TakePendingAssembly()
    {
        if (_ready is not { } build) return null;
        _ready = null;
        var (assembly, context) = ScriptCompiler.Load(build, ++_generation);
        var old = _context;
        _context = context;
        old?.Unload();
        Status = ScriptStatus.Idle;
        return assembly;
    }

    public void Dispose()
    {
        _watcher?.Dispose();
        _context?.Unload();
    }
}
