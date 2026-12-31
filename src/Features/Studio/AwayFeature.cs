using System.Windows.Threading;
using Microsoft.Win32;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Studio;

/// Counts what finished quietly while nobody was there, and says it in one short note on your return.
public sealed class AwayFeature : IslandFeature, IAwayNews
{
    static readonly TimeSpan Away = TimeSpan.FromMinutes(2), Back = TimeSpan.FromSeconds(5), AfterUnlock = TimeSpan.FromSeconds(3);

    FeatureContext? _ctx;
    DispatcherTimer? _wait;
    SessionSwitchEventHandler? _session;
    readonly HashSet<(string Kind, string Which)> _missed = new();
    bool _locked;
    DateTime _unlocked;

    // test seams
    internal Func<TimeSpan> Idle = UserIdle.Time;
    internal Func<DateTime> Now = () => DateTime.UtcNow;

    public override string Id => "away";
    public override string Name => "While you were away";
    public override string Description => "One short note about downloads, renders and Claude replies that finished while you were gone.";
    public override int Order => 138;

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        _missed.Clear();
        _locked = false;
        _wait = new DispatcherTimer(DispatcherPriority.Normal, context.Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _wait.Tick += (_, _) => Log.Try("away", Look);
        _wait.Stop();                    // runs only while something is waiting to be said
        _session = (_, e) =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock) context.Ui(() => Locked(true));
            else if (e.Reason == SessionSwitchReason.SessionUnlock) context.Ui(() => Locked(false));
        };
        SystemEvents.SessionSwitch += _session;
        context.Services.Add<IAwayNews>(this);
    }

    public override void Stop()
    {
        if (_session != null) SystemEvents.SessionSwitch -= _session;
        _session = null;
        _wait?.Stop(); _wait = null;
        _ctx?.Services.Remove<IAwayNews>(this);
        _missed.Clear();
        _ctx = null;
    }

    internal void Locked(bool locked)
    {
        _locked = locked;
        if (!locked) _unlocked = Now();
    }

    /// kind: "download", "render" or "claude". which: the file or session, so that each is counted once.
    public void Add(string kind, string which)
    {
        if (_ctx == null || !(_locked || Idle() >= Away)) return;       // somebody was there to see it
        _missed.Add((kind, which));
        _wait?.Start();
    }

    internal void Look()
    {
        if (_ctx == null || _missed.Count == 0) { _wait?.Stop(); return; }
        if (_locked || Now() - _unlocked < AfterUnlock || Idle() > Back) return;
        if (_ctx.Island.State == IslandState.Hidden) return;             // a full-screen program: wait for it
        _ctx.Island.ShowBeside(new SideNote("\uE823", Words(_missed)));
        _missed.Clear();
        _wait?.Stop();
    }

    internal static string Words(IReadOnlyCollection<(string Kind, string Which)> missed)
    {
        var kinds = missed.Select(m => m.Kind).Distinct().ToList();
        int n = missed.Count;
        if (kinds.Count != 1) return $"{n} while away";
        return kinds[0] switch
        {
            "download" => n == 1 ? "1 download" : $"{n} downloads",
            "render" => n == 1 ? "1 render done" : $"{n} renders done",
            _ => n == 1 ? "Claude is done" : $"{n} Claude done",
        };
    }

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        yield return new DemoScene { Name = "away-note", State = IslandState.Idle, Beside = new SideNote("\uE823", "3 while away") };
    }
}
