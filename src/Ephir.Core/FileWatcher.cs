namespace Ephir;

/// <summary>
/// Watches a single file and reports changes on the main thread via <see cref="PollChanged"/>.
/// Editors often write files in several steps, so changes are debounced.
/// In a folder that doesn't exist (a built game has its assets in one pack) it reports nothing.
/// </summary>
public sealed class FileWatcher : IDisposable
{
    readonly FileSystemWatcher? _watcher;
    readonly TimeSpan _debounce = TimeSpan.FromMilliseconds(150);
    long _lastEventTicks;
    volatile bool _dirty;

    public string FilePath { get; }

    public FileWatcher(string filePath)
    {
        FilePath = System.IO.Path.GetFullPath(filePath);
        var folder = System.IO.Path.GetDirectoryName(FilePath)!;
        if (!Directory.Exists(folder)) return;
        _watcher = new FileSystemWatcher(folder, System.IO.Path.GetFileName(FilePath))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
            EnableRaisingEvents = true,
        };
        _watcher.Changed += OnEvent;
        _watcher.Created += OnEvent;
        _watcher.Renamed += OnEvent; // many editors save via rename
    }

    void OnEvent(object sender, FileSystemEventArgs e)
    {
        Interlocked.Exchange(ref _lastEventTicks, DateTime.UtcNow.Ticks);
        _dirty = true;
    }

    /// <summary>True once per change, after the file has been quiet for a short moment.</summary>
    public bool PollChanged()
    {
        if (!_dirty) return false;
        if (DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastEventTicks) < _debounce.Ticks) return false;
        _dirty = false;
        return true;
    }

    public void Dispose() => _watcher?.Dispose();
}
