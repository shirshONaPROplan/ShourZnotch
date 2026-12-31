using System.IO;

namespace ShourZnotch.Features.Studio;

public readonly record struct FileFacts(long Length, DateTime WriteUtc, DateTime CreatedUtc);

public sealed record RenderTick(IReadOnlyList<string>? Announce, int Running, string? Latest);

/// Decides when a render is finished and how finished renders are grouped (DESIGN B2). No watcher, no UI:
/// the clock and the file questions are passed in, so it can be checked with made-up values. One thread at a time.
sealed class RenderBatcher(DateTime startedUtc)
{
    public static readonly string[] Extensions = { ".png", ".jpg", ".jpeg", ".tif", ".tiff", ".exr", ".mp4", ".mov" };
    static readonly TimeSpan PictureQuiet = TimeSpan.FromSeconds(3), VideoQuiet = TimeSpan.FromSeconds(10),
                             Collect = TimeSpan.FromSeconds(10), BatchEnd = TimeSpan.FromSeconds(30), GiveUp = TimeSpan.FromMinutes(10);

    sealed class Pending
    {
        public long Length = -1;
        public DateTime Write, Since;
    }

    readonly Dictionary<string, Pending> _pending = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (long, DateTime)> _reported = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> _batch = new();
    DateTime _batchStart, _lastFinished;
    int _announced;
    bool _showing;

    public bool Idle => _pending.Count == 0 && _batch.Count == 0;

    public static bool Wanted(string path)
    {
        var name = Path.GetFileName(path);
        if (name.Length == 0 || name[0] is '~' or '.') return false;
        return Extensions.Contains(Path.GetExtension(name), StringComparer.OrdinalIgnoreCase);
    }

    /// A file was created, changed or renamed.
    public void Seen(string path, DateTime now)
    {
        if (Wanted(path) && !_pending.ContainsKey(path)) _pending[path] = new Pending { Since = now };
    }

    /// facts returns null when the file is gone; canOpen must try to open it for reading while refusing writers.
    public RenderTick Tick(DateTime now, Func<string, FileFacts?> facts, Func<string, bool> canOpen)
    {
        foreach (var (path, p) in _pending.ToArray())
        {
            if (facts(path) is not { } f) { _pending.Remove(path); continue; }

            if (f.Length != p.Length || f.WriteUtc != p.Write)
            {
                p.Length = f.Length; p.Write = f.WriteUtc; p.Since = now;
                continue;
            }

            // a copy keeps the old write time of its source but gets a new creation time
            var newest = f.WriteUtc > f.CreatedUtc ? f.WriteUtc : f.CreatedUtc;
            if (newest < startedUtc.AddSeconds(-2) || (_reported.TryGetValue(path, out var seen) && seen == (f.Length, f.WriteUtc)))
            {
                _pending.Remove(path);
                continue;
            }

            var extension = Path.GetExtension(path).ToLowerInvariant();
            var quiet = extension is ".mp4" or ".mov" ? VideoQuiet : PictureQuiet;
            if (now - p.Since < quiet) continue;

            if (f.Length > 0 && canOpen(path))
            {
                _pending.Remove(path);
                _reported[path] = (f.Length, f.WriteUtc);
                if (_batch.Count == 0) { _batchStart = now; _announced = 0; _showing = false; }
                _batch.Remove(path);      // rendered again within the same batch: count it once
                _batch.Add(path);
                _lastFinished = now;
            }
            else if (now - p.Since > GiveUp) _pending.Remove(path);
        }

        if (_batch.Count == 0) return new RenderTick(null, 0, null);

        IReadOnlyList<string>? announce = null;
        var latest = _batch[^1];
        bool quietLong = now - _lastFinished >= BatchEnd;
        bool collected = now - _batchStart >= Collect;

        // one alert once the first 10 s are over, unless more files are still being written
        if (_announced == 0 && collected && (_pending.Count == 0 || quietLong))
        {
            announce = _batch.ToArray();
            _announced = _batch.Count;
        }
        if (collected && (_pending.Count > 0 || _batch.Count > _announced)) _showing = true;

        if (quietLong)
        {
            if (_batch.Count > _announced) announce = _batch.ToArray();
            _batch.Clear();
            _showing = false;
        }
        return new RenderTick(announce, _showing ? _batch.Count : 0, latest);
    }
}
