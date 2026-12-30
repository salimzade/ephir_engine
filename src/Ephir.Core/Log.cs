namespace Ephir;

public enum LogLevel { Trace, Info, Warn, Error }

/// <summary>Minimal engine logger. Writes colored lines to the console.</summary>
public static class Log
{
    public static LogLevel MinLevel { get; set; } = LogLevel.Info;
    static readonly Lock Sync = new();

    /// <summary>Raised for every message that passes <see cref="MinLevel"/> (e.g. for an in-game console).</summary>
    public static event Action<LogLevel, string, DateTime>? Logged;

    static StreamWriter? _file;

    /// <summary>
    /// Also writes messages to a file, starting it anew: a built game has no console. A file that can't be written
    /// (a full disk, a second copy of the game) is only a warning.
    /// </summary>
    public static void ToFile(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            var file = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read)) { AutoFlush = true };
            lock (Sync)
            {
                _file?.Dispose();
                _file = file;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Warn($"No log file: {e.Message}");
        }
    }

    /// <summary>Stops writing to the file of <see cref="ToFile"/>.</summary>
    public static void CloseFile()
    {
        lock (Sync)
        {
            _file?.Dispose();
            _file = null;
        }
    }

    public static void Trace(string message) => Write(LogLevel.Trace, message);
    public static void Info(string message) => Write(LogLevel.Info, message);
    public static void Warn(string message) => Write(LogLevel.Warn, message);
    public static void Error(string message) => Write(LogLevel.Error, message);

    public static void Write(LogLevel level, string message)
    {
        if (level < MinLevel) return;
        var now = DateTime.Now;
        lock (Sync)
        {
            var previous = Console.ForegroundColor;
            Console.ForegroundColor = level switch
            {
                LogLevel.Trace => ConsoleColor.DarkGray,
                LogLevel.Warn => ConsoleColor.Yellow,
                LogLevel.Error => ConsoleColor.Red,
                _ => ConsoleColor.Gray,
            };
            var line = $"[{now:HH:mm:ss.fff}] [{level,-5}] {message}";
            Console.WriteLine(line);
            Console.ForegroundColor = previous;
            try { _file?.WriteLine(line); }
            catch (IOException) { _file = null; } // a full disk must not stop the game
        }
        Logged?.Invoke(level, message, now);
    }
}
