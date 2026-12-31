using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using ShourZnotch.Core;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace ShourZnotch.Features.Studio;

/// What Claude Code is doing. Sessions with ShourZnotch's hooks say so themselves (through shourznotch-signal and a named
/// pipe); the rest are guessed from the write times of their session files, which are never opened.
public sealed class ClaudeSettings
{
    public bool Mascot { get; set; } = true;
}

public sealed class ClaudeStatusFeature : IslandFeature
{
    FeatureContext? _ctx;
    ClaudeSessions _sessions = new();
    ClaudeActivity? _activity;
    FileSystemWatcher? _watcher;
    SignalPipe? _pipe;
    DispatcherTimer? _tick;
    EventHandler? _foreground;
    Dictionary<string, string> _names = new();
    // test seam: how long the keyboard and mouse have been still
    internal Func<TimeSpan> Idle = UserIdle.Time;
    bool _working;
    readonly HashSet<string> _heard = new();      // sessions whose hooks have been heard from, for the log

    // test seam: other folders
    internal string? Root = null;
    internal string? SessionsFolder = null;

    public override string Id => "claude";
    public override string Name => "Claude status";
    public override string Description => "Shows what Claude Code is doing and tells you when it needs you.";
    public override int Order => 130;

    static string ClaudeFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        _sessions = new ClaudeSessions();
        _activity = new ClaudeActivity(OpenClaude);
        context.Activities.Register(_activity);
        // the slow check: for sessions without hooks, for expiry and for the minutes shown
        _tick = new DispatcherTimer(DispatcherPriority.Normal, context.Dispatcher) { Interval = TimeSpan.FromSeconds(5) };
        _tick.Tick += (_, _) => Log.Try("claude status", () => Tick(DateTime.UtcNow));
        _tick.Stop();
        _foreground = (_, _) => Log.Try("claude status", () => Refresh(DateTime.UtcNow));
        context.Foreground.Changed += _foreground;

        _pipe = new SignalPipe($"ShourZnotch.claude.{context.Instance}", line =>
        {
            if (HookMessage.Parse(line) is { } message) context.Ui(() => OnHook(context, message, DateTime.UtcNow));
        }, context.Log);

        context.Settings.Changed += OnSettings;
        Refresh(DateTime.UtcNow);                  // the mascot is there from the start

        var root = Root ?? Path.Combine(ClaudeFolder, "projects");
        if (!Directory.Exists(root)) return;     // Claude Code is not installed: nothing to watch
        try
        {
            _watcher = new FileSystemWatcher(root, "*.jsonl")
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024,
            };
            var last = new Dictionary<string, long>();      // at most one call a second for each session
            void Written(object sender, FileSystemEventArgs e)
            {
                if (ClaudeSessions.SessionOfFile(e.Name ?? "") is not { } session) return;
                lock (last)
                {
                    long now = Environment.TickCount64;
                    if (last.TryGetValue(session, out var at) && now - at < 1000) return;
                    last[session] = now;
                }
                context.Ui(() => OnWrite(context, session, DateTime.UtcNow));
            }
            _watcher.Changed += Written;
            _watcher.Created += Written;
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) { context.Log($"Claude status: {ex.Message}"); }
    }

    public override void Stop()
    {
        if (_ctx != null) _ctx.Settings.Changed -= OnSettings;
        _pipe?.Dispose(); _pipe = null;
        _watcher?.Dispose(); _watcher = null;
        _tick?.Stop(); _tick = null;
        if (_ctx != null && _foreground != null) _ctx.Foreground.Changed -= _foreground;
        _foreground = null;
        if (_activity != null) _ctx?.Activities.Unregister(_activity);
        _activity = null;
        _ctx = null;
    }

    void OnSettings(string section) { if (section == "claude") Refresh(DateTime.UtcNow); }

    internal void OnHook(FeatureContext context, HookMessage message, DateTime now)
    {
        if (!ReferenceEquals(context, _ctx)) return;
        if (_heard.Add(message.Session)) context.Log($"Claude hooks: first message from a session ({message.Event})");
        var (news, session) = _sessions.Hook(message, now);
        if (session != null)
        {
            ReadNames();
            // no need to say so when the user is already looking at Claude; finishing only ticks its circle
            if (!ClaudeInFront && news is ClaudeNews.NeedsYou or ClaudeNews.Failed)
                context.Island.ShowBeside(new SideNote("\uE7BA", news != ClaudeNews.Failed ? "Claude needs you"
                    : session.Limit is { Length: > 0 } back ? $"Back at {back}" : session.Limit != null ? "Claude limit" : "Claude error"));
            if (news is ClaudeNews.Finished or ClaudeNews.Failed) context.Services.Get<IAwayNews>()?.Add("claude", session.Id);
            if (news == ClaudeNews.NeedsYou) context.Log("Claude status: needs you");
        }
        Refresh(now);
    }

    void OnWrite(FeatureContext context, string session, DateTime now)
    {
        if (!ReferenceEquals(context, _ctx)) return;
        bool fresh = !_sessions.All.Any(s => s.Id.Equals(session, StringComparison.OrdinalIgnoreCase));
        _sessions.Written(session, now);
        if (!fresh || !_sessions.All.Any(s => s.Id.Equals(session, StringComparison.OrdinalIgnoreCase))) return;
        ReadNames();
        Refresh(now);
    }

    void Tick(DateTime now)
    {
        if (_ctx == null) return;
        _sessions.Tick(now, Idle() > TimeSpan.FromMinutes(2));
        ReadNames();
        Refresh(now);
    }

    void ReadNames()
    {
        if (_sessions.All.Count == 0) return;
        _names = SessionNames.Read(SessionsFolder ?? Path.Combine(ClaudeFolder, "sessions"));
        _sessions.SetNames(_names);
    }

    bool ClaudeInFront => string.Equals(_ctx?.Foreground.ProcessName, "claude", StringComparison.OrdinalIgnoreCase);

    /// Like music, the island does not show Claude while Claude is in front - except a session waiting for an answer,
    /// which may not be the one on screen.
    void Refresh(DateTime now)
    {
        if (_activity == null || _tick == null) return;
        var all = _sessions.All;
        if (all.Count > 0) { if (!_tick.IsEnabled) _tick.Start(); }
        else _tick.Stop();

        // nobody is at work if no Claude is running at all
        bool gone = _ctx is { Instance: "main" } && all.Any(s => s.State != SessionState.Done) && !ClaudeRuns();
        var rows = all.Where(s => ClaudeSessions.Believed(s, now) && !(gone && s.State != SessionState.Done && !(s.Hooked && now - s.LastSeen < TimeSpan.FromMinutes(1)))).Select(s => new SessionRow(s.Name, s.State, s.Failed, now - s.Started, s.Agents, s.Limit, s.Did, s.Doing, s.LastSeen)).ToList();
        bool working = rows.Any(r => r.State == SessionState.Working);
        if (working != _working) _ctx?.Log($"Claude status: {(working ? "working" : "quiet")}");
        _working = working;
        // shown while it works even with Claude in front: the pill is where its steps are followed
        // with the mascot on, the bubble never leaves; a test run shows only what it feeds in
        bool resident = _ctx is { Instance: "main" } && _ctx.Settings.Get<ClaudeSettings>("claude").Mascot;
        _activity.Show(resident || rows.Count > 0 && (!ClaudeInFront || rows.Any(r => r.State != SessionState.Done)), rows);
    }

    /// The window if there is one; if Claude is closed, or only sits by the clock, it is started.
    bool OpenClaude()
    {
        if (OpenClaudeWindow()) return true;
        if (_ctx is not { Instance: "main" }) return false;
        try
        {
            using var started = Process.Start(new ProcessStartInfo("claude://") { UseShellExecute = true });
            return true;
        }
        catch (Exception ex) { _ctx.Log($"Claude status: could not open Claude: {ex.Message}"); return false; }
    }

    // asked on every hook message, so the answer is kept for 5 s: listing processes takes a few milliseconds
    long _askedAt = -5000;
    bool _runs;

    bool ClaudeRuns()
    {
        if (Environment.TickCount64 - _askedAt < 5000) return _runs;
        _askedAt = Environment.TickCount64;
        var processes = Process.GetProcessesByName("claude");
        foreach (var p in processes) p.Dispose();
        return _runs = processes.Length > 0;
    }

    static bool OpenClaudeWindow()
    {
        var processes = Process.GetProcessesByName("claude");
        try
        {
            // many processes are called claude; only one of them owns the window
            var window = processes.Select(p => p.MainWindowHandle).FirstOrDefault(h => h != 0);
            if (window == 0) return false;
            if (IsIconic(window)) ShowWindow(window, 9 /* SW_RESTORE */);
            return SetForegroundWindow(window);
        }
        finally { foreach (var p in processes) p.Dispose(); }
    }

    [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);

    public override FrameworkElement CreateSettingsView(FeatureContext context)
    {
        var s = context.Settings.Get<ClaudeSettings>("claude");
        var page = new StackPanel();
        page.Children.Add(SettingsUi.Toggle("Keep the mascot when Claude is idle", s.Mascot, v => { s.Mascot = v; context.Settings.Save("claude"); }));
        page.Children.Add(new TextBlock
    {
        Text = "With ShourZnotch's hooks in Claude's settings, sessions report when they work, need you or finish. "
             + "Without them ShourZnotch guesses from the write times of session files and never opens them. "
             + "Session names come from Claude's small list of running sessions.",
        TextWrapping = TextWrapping.Wrap, Opacity = 0.75,
    });
        return page;
    }

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        static SessionRow Row(string name, SessionState state, int minutes) => new(name, state, false, TimeSpan.FromMinutes(minutes));
        ClaudeActivity Make(params SessionRow[] rows)
        {
            var a = new ClaudeActivity(() => false);
            a.Show(true, rows);
            return a;
        }
        var working = Row("Website", SessionState.Working, 12) with { Did = "Read sidebar.tsx, 741 lines", Doing = "Thinking" };
        var waiting = Row("Design sheets", SessionState.Waiting, 4);
        var done = Row("Release notes", SessionState.Done, 30);

        yield return new DemoScene { Name = "claude-agents-compact", State = IslandState.Idle, Right = Make(working with { Agents = 2 }) };
        yield return new DemoScene { Name = "claude-compact", State = IslandState.Idle, Right = Make(working) };
        yield return new DemoScene { Name = "claude-thinking", State = IslandState.Expanded, Attached = Make(working), MorphFrom = IslandState.Compact };
        yield return new DemoScene { Name = "claude-expanded", State = IslandState.Expanded, Attached = Make(working), MorphFrom = IslandState.Compact };
        yield return new DemoScene { Name = "claude-waiting-compact", State = IslandState.Compact, Attached = new SampleMusic(), Right = Make(waiting, working), MorphFrom = IslandState.Idle };
        yield return new DemoScene { Name = "claude-done-compact", State = IslandState.Idle, Right = Make(done) };
        yield return new DemoScene { Name = "claude-limit", State = IslandState.Idle, Right = Make(new SessionRow("Website", SessionState.Done, true, TimeSpan.FromMinutes(40), 0, "9:40pm")) };
        yield return new DemoScene { Name = "claude-three-expanded", State = IslandState.Expanded, Attached = Make(waiting, working, done), MorphFrom = IslandState.Compact };
        yield return new DemoScene { Name = "claude-many-expanded", State = IslandState.Expanded, Attached = Make(waiting, working, working, done, done, done) };
    }
}
