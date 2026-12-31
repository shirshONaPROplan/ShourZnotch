using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Studio;

/// When a program that froze is worth mentioning: not answering for 20 seconds, then answering again for 3,
/// while you are somewhere else. No OS calls; time is passed in.
sealed class ReadyRule
{
    static readonly TimeSpan Long = TimeSpan.FromSeconds(20), Back = TimeSpan.FromSeconds(3);
    DateTime? _frozenSince, _backSince;
    bool _wasLong;

    /// True once, when the program has come back after a long freeze.
    public bool Sample(bool hung, bool inFront, DateTime now)
    {
        if (hung)
        {
            _backSince = null;
            _frozenSince ??= now;
            if (now - _frozenSince >= Long) _wasLong = true;
            return false;
        }
        _frozenSince = null;
        if (!_wasLong) return false;
        if (inFront) { _wasLong = false; return false; }      // you are looking at it
        _backSince ??= now;
        if (now - _backSince < Back) return false;
        _wasLong = false;
        return true;
    }
}

/// A tick beside the time when a heavy program answers again. A press on it goes there.
public sealed class ReadyFeature : IslandFeature
{
    const string Key = "ready";
    static readonly string[] Programs = { "Revit", "acad", "SketchUp", "Photoshop", "InDesign" };

    FeatureContext? _ctx;
    DispatcherTimer? _look;
    EventHandler? _foreground;
    readonly Dictionary<nint, (string Name, ReadyRule Rule)> _windows = new();
    int _looks;
    string? _marked;

    public override string Id => Key;
    public override string Name => "Ready again";
    public override string Description => "A tick beside the time when Revit, AutoCAD, SketchUp, Photoshop or InDesign answers again after a long freeze.";
    public override int Order => 136;

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        _windows.Clear();
        _looks = 0;
        _marked = null;
        _look = new DispatcherTimer(DispatcherPriority.Normal, context.Dispatcher) { Interval = TimeSpan.FromSeconds(2) };
        _look.Tick += (_, _) => { if (!ShourZnotch.Core.Decor.Locked) Log.Try("ready", Look); };
        _look.Start();
        _foreground = (_, _) => { if (_marked != null && string.Equals(_ctx?.Foreground.ProcessName, _marked, StringComparison.OrdinalIgnoreCase)) Clear(); };
        context.Foreground.Changed += _foreground;
    }

    public override void Stop()
    {
        _look?.Stop(); _look = null;
        if (_ctx != null && _foreground != null) _ctx.Foreground.Changed -= _foreground;
        _foreground = null;
        Clear();
        _ctx = null;
    }

    void Look()
    {
        if (_looks++ % 5 == 0) _ = FindWindows();
        foreach (var (window, (name, rule)) in _windows) Sample(rule, name, IsHungAppWindow(window), window, DateTime.UtcNow);
    }

    internal void Sample(ReadyRule rule, string name, bool hung, nint window, DateTime now)
    {
        if (_ctx == null) return;
        bool front = string.Equals(_ctx.Foreground.ProcessName, name, StringComparison.OrdinalIgnoreCase);
        if (!rule.Sample(hung, front, now)) return;
        _marked = name;
        _ctx.Log($"{name} is ready again");
        _ctx.Island.SetMark(Key, new IslandMark("\uE73E", Theme.Green, () =>
        {
            if (IsIconic(window)) ShowWindow(window, 9 /* SW_RESTORE */);
            SetForegroundWindow(window);
            Clear();
        }, 2));
    }

    void Clear()
    {
        _marked = null;
        _ctx?.Island.SetMark(Key, null);
    }

    async Task FindWindows()
    {
        var context = _ctx;
        // one list of processes, made off the thread that draws the island
        var found = await Task.Run(() =>
        {
            var windows = new List<(nint Window, string Name)>();
            foreach (var process in Process.GetProcesses())
                using (process)
                {
                    try
                    {
                        if (Programs.FirstOrDefault(p => p.Equals(process.ProcessName, StringComparison.OrdinalIgnoreCase)) is { } name
                            && process.MainWindowHandle is var window && window != 0) windows.Add((window, name));
                    }
                    catch (InvalidOperationException) { }      // it has just ended
                }
            return windows;
        });
        if (!ReferenceEquals(context, _ctx)) return;
        foreach (var (window, name) in found)
            if (!_windows.ContainsKey(window)) _windows[window] = (name, new ReadyRule());
        // a frozen program may report no main window for a while: keep the ones that still exist
        foreach (var gone in _windows.Keys.Where(w => !IsWindow(w)).ToList()) _windows.Remove(gone);
    }

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        yield return new DemoScene { Name = "ready-mark", State = IslandState.Idle, Marks = new Dictionary<string, IslandMark> { [Key] = new("\uE73E", Theme.Green, () => { }, 2) } };
    }

    [DllImport("user32.dll")] static extern bool IsHungAppWindow(nint window);
    [DllImport("user32.dll")] static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);
}
