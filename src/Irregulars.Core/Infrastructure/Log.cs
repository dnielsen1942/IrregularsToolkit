namespace Irregulars.Core.Infrastructure;

/// <summary>Tiny file logger for the app's own diagnostics (not the game's log).</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string? _file;

    public static void Init(AppPaths paths) =>
        _file = Path.Combine(paths.Logs, $"app-{DateTime.Now:yyyyMMdd}.log");

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg, Exception? ex = null) => Write("ERROR", ex is null ? msg : $"{msg}: {ex}");

    private static void Write(string level, string msg)
    {
        if (_file is null) return;
        try
        {
            lock (Gate) File.AppendAllText(_file, $"{DateTime.Now:HH:mm:ss.fff} [{level}] {msg}{Environment.NewLine}");
        }
        catch { /* logging must never crash the app */ }
    }
}
