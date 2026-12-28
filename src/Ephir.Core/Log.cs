namespace Ephir;

public enum LogLevel { Trace, Info, Warn, Error }

/// <summary>Minimal engine logger. Writes colored lines to the console.</summary>
public static class Log
{
    public static LogLevel MinLevel { get; set; } = LogLevel.Info;
    static readonly Lock Sync = new();

    /// <summary>Raised for every message that passes <see cref="MinLevel"/> (e.g. for an in-game console).</summary>
    public static event Action<LogLevel, string, DateTime>? Logged;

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
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] [{level,-5}] {message}");
            Console.ForegroundColor = previous;
        }
        Logged?.Invoke(level, message, now);
    }
}
