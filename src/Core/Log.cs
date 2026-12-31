using System.IO;

namespace ShourZnotch.Core;

/// data\shourznotch.log, one line per entry, capped at 1 MB. Thread safe. Never throws.
static class Log
{
    static readonly object Gate = new();
    static string? _path;

    public static void Init(string path) { lock (Gate) _path = path; }

    /// Number of exceptions caught by Try since start (snapshot exit code).
    public static int Failures { get; private set; }

    public static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                if (_path == null) return;
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                var file = new FileInfo(_path);
                if (file.Exists && file.Length > 1_000_000) File.Move(_path, _path + ".old", true);
                File.AppendAllText(_path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
            }
        }
        catch { /* logging must never take the app down */ }
    }

    /// Runs code we do not own (features, views); a failure is logged and swallowed.
    public static bool Try(string what, Action action)
    {
        try { action(); return true; }
        catch (Exception ex) { Failures++; Write($"{what}: {ex}"); return false; }
    }
}
