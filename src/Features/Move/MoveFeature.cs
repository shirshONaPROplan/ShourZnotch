using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using ShourZnotch.Core;
using ShourZnotch.Features.NowPlaying;
using ShourZnotch.Features.Privacy;
using ShourZnotch.Features.Studio;
using Windows.Media.Control;
using Path = System.IO.Path;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

namespace ShourZnotch.Features.Move;

/// Suggests a short walk after a long sit, a silent eye rest, and sums up the day before. Stores daily totals only.
public sealed class MoveFeature : IslandFeature
{
    static readonly TimeSpan Every = TimeSpan.FromSeconds(15), SaveEvery = TimeSpan.FromMinutes(5);
    static readonly TimeSpan EyeShown = TimeSpan.FromSeconds(20), BeforeJury = TimeSpan.FromHours(2), AfterUnlock = TimeSpan.FromSeconds(6);

    const string EyeDot = "eye";

    FeatureContext? _ctx;
    MoveTracker _tracker = new(new MoveData());
    MoveActivity? _activity;
    DispatcherTimer? _tick, _eye, _summary;
    SessionSwitchEventHandler? _session;
    PowerModeChangedEventHandler? _power;
    Manager? _media;
    DateTime _saved;
    bool _locked;

    // test seams: the clock, the age of the last input, video or call, and Windows' own "do not disturb"
    internal Func<DateTime> Now = () => DateTime.Now;
    internal Func<TimeSpan> Idle = IdleTime;
    internal Func<bool>? Playing = null;
    internal Func<bool> WindowsQuiet = IsWindowsQuiet;
    internal MoveTracker Tracker => _tracker;
    internal string? Yesterday { get; private set; }

    public override string Id => "move";
    public override string Name => "Move";
    public override string Description => "Suggests a short walk after a long sit, and a quiet eye rest.";
    public override int Order => 150;

    MoveSettings Settings => _ctx!.Settings.Get<MoveSettings>(MoveSettings.Section);
    string DataFile => Path.Combine(_ctx!.Settings.DataDirectory, "move.json");

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        _tracker = new MoveTracker(Load(context));
        _activity = new MoveActivity(Snooze, TookBreak);
        context.Activities.Register(_activity);
        _saved = Now();

        _tick = new DispatcherTimer(DispatcherPriority.Normal, context.Dispatcher) { Interval = Every };
        _tick.Tick += (_, _) => Log.Try("move", Tick);
        _eye = new DispatcherTimer(DispatcherPriority.Normal, context.Dispatcher) { Interval = EyeShown };
        _eye.Tick += (_, _) => { _eye!.Stop(); _ctx?.Island.SetIndicator(EyeDot, null); };
        _summary = new DispatcherTimer(DispatcherPriority.Normal, context.Dispatcher) { Interval = AfterUnlock };
        _summary.Tick += (_, _) => { _summary!.Stop(); Log.Try("move summary", Summarise); };
        _eye.Stop(); _summary.Stop();

        _session = (_, e) =>
        {
            if (e.Reason == SessionSwitchReason.SessionLock) context.Ui(Lock);
            else if (e.Reason == SessionSwitchReason.SessionUnlock) context.Ui(Unlock);
        };
        _power = (_, e) =>
        {
            if (e.Mode == PowerModes.Suspend) context.Ui(Lock);
            else if (e.Mode == PowerModes.Resume) context.Ui(Unlock);
        };
        SystemEvents.SessionSwitch += _session;
        SystemEvents.PowerModeChanged += _power;

        _ = ConnectMedia(context);
        _tracker.Tick(Now(), Idle(), false);
        _tick.Start();
        _summary.Start();          // a shutdown gives no unlock: a new day may start with ShourZnotch starting
    }

    public override void Stop()
    {
        if (_ctx != null) Save();
        if (_session != null) SystemEvents.SessionSwitch -= _session;
        if (_power != null) SystemEvents.PowerModeChanged -= _power;
        _session = null; _power = null;
        _tick?.Stop(); _eye?.Stop(); _summary?.Stop();
        _tick = _eye = _summary = null;
        _ctx?.Island?.SetIndicator(EyeDot, null);
        if (_activity != null) _ctx?.Activities.Unregister(_activity);
        _activity = null;
        _media = null;
        _ctx = null;
    }

    async Task ConnectMedia(FeatureContext context)
    {
        try
        {
            var manager = await Manager.RequestAsync();
            if (ReferenceEquals(context, _ctx)) _media = manager;
        }
        catch (Exception ex) { context.Log($"Move: media sessions unavailable: {ex.Message}"); }
    }

    internal void Lock()
    {
        if (_ctx == null) return;
        _locked = true;
        _tracker.Lock(Now());
        _tick?.Stop();             // nothing runs while the screen is locked
        _eye?.Stop();
        _ctx.Island?.SetIndicator(EyeDot, null);
        Save();
    }

    internal void Unlock()
    {
        if (_ctx == null) return;
        _locked = false;
        _tracker.Unlock(Now());
        _tick?.Start();
        _summary?.Stop(); _summary?.Start();       // after the unlock animation
        Refresh(Now());
    }

    internal void Tick()
    {
        if (_ctx == null || _locked) return;
        var now = Now();
        var idle = Idle();
        // a video or a call only matters once the hands have been still for a while
        bool playing = idle >= MoveTracker.Present && (Playing?.Invoke() ?? SomethingPlaying());
        _tracker.Tick(now, idle, playing);
        Refresh(now);

        var s = Settings;
        var sitFor = TimeSpan.FromMinutes(s.SitMinutes);
        if (_tracker.WalkDue(now, sitFor) && !Quiet(now))
        {
            _tracker.Cued(now);
            _ctx.Island?.ShowBeside(new SideNote(MoveActivity.Walk, "Time to walk"));
        }
        if (s.EyeCue && _tracker.EyeDue(now, TimeSpan.FromMinutes(s.EyeMinutes), sitFor) && !Quiet(now))
        {
            _ctx.Island?.SetIndicator(EyeDot, Theme.Purple);
            _eye?.Stop(); _eye?.Start();
        }
        if (now - _saved >= SaveEvery) Save();
    }

    void Refresh(DateTime now)
    {
        if (_ctx == null || _activity == null) return;
        var sitFor = TimeSpan.FromMinutes(Settings.SitMinutes);
        if (_tracker.Away || _tracker.Sitting < sitFor) { _activity.Show(null); return; }
        // whole minutes, so that the views only change when what they say changes
        static TimeSpan Minutes(TimeSpan t) => TimeSpan.FromMinutes(Math.Floor(t.TotalMinutes));
        _activity.Show(new MoveStatus(Minutes(_tracker.Sitting), sitFor, Yesterday));
    }

    void Snooze()
    {
        if (_ctx == null) return;
        _tracker.Snooze(Now());
        _ctx.Island?.Collapse();
    }

    void TookBreak()
    {
        if (_ctx == null) return;
        var now = Now();
        _tracker.TookBreak(now, TimeSpan.FromMinutes(Settings.WalkMinutes));
        _ctx.Island?.Collapse();
        Refresh(now);
        Save();
    }

    /// Times when a suggestion should wait: full screen, alerts paused, Windows' own quiet states, and the last two
    /// hours before the jury.
    internal bool Quiet(DateTime now)
    {
        if (_ctx == null) return true;
        if (_ctx.Island?.State == IslandState.Hidden || _ctx.Activities.AlertsPaused || WindowsQuiet()) return true;
        var target = JuryClock.Target(_ctx.Settings.Get<JurySettings>(JurySettings.Section));
        return target is { } at && at - now > TimeSpan.Zero && at - now <= BeforeJury;
    }

    /// Video or a call in the program in front. Spotify is left out: music does not keep anyone in their chair.
    bool SomethingPlaying()
    {
        if (_ctx == null) return false;
        var front = _ctx.Foreground.ProcessName;
        if (front.Length == 0) return false;
        try
        {
            foreach (var session in _media?.GetSessions() ?? (IReadOnlyList<GlobalSystemMediaTransportControlsSession>)Array.Empty<GlobalSystemMediaTransportControlsSession>())
            {
                if (session.GetPlaybackInfo()?.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing) continue;
                var name = PlayerWindows.ProcessNameFor(session.SourceAppUserModelId ?? "");
                if (name != null && !name.Equals("Spotify", StringComparison.OrdinalIgnoreCase)
                    && name.Equals(front, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        catch (Exception) { }
        var caller = ConsentStore.Now("microphone") ?? ConsentStore.Now("webcam");
        return caller != null && (caller.Contains(front, StringComparison.OrdinalIgnoreCase) || front.Contains(caller, StringComparison.OrdinalIgnoreCase));
    }

    /// Once a day: what the last day with anything in it looked like.
    internal void Summarise()
    {
        if (_ctx == null || _locked) return;
        var now = Now();
        var today = MoveTracker.Key(now);
        if (_tracker.Data.SummarySaid == today) return;
        if (_tracker.Previous(now) is not { } day) return;
        _tracker.Data.SummarySaid = today;
        var date = DateTime.ParseExact(day.Date, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var when = date == now.Date.AddDays(-1) ? "Yesterday" : date.ToString("dddd", System.Globalization.CultureInfo.InvariantCulture);
        // on the sitting card, not across the island
        Yesterday = $"{when}: {MoveActivity.Span(TimeSpan.FromSeconds(day.SittingSeconds))} sitting, {day.Breaks} {(day.Breaks == 1 ? "break" : "breaks")}";
        Save();
    }

    // ---------- the file ----------

    static MoveData Load(FeatureContext context)
    {
        var file = Path.Combine(context.Settings.DataDirectory, "move.json");
        try
        {
            if (File.Exists(file)) return JsonSerializer.Deserialize<MoveData>(File.ReadAllText(file)) ?? new MoveData();
        }
        catch (Exception ex) { context.Log($"Move: {file} could not be read: {ex.Message}"); }
        return new MoveData();
    }

    void Save()
    {
        if (_ctx == null) return;
        _saved = Now();
        try
        {
            Directory.CreateDirectory(_ctx.Settings.DataDirectory);
            File.WriteAllText(DataFile + ".tmp", JsonSerializer.Serialize(_tracker.Data));
            File.Move(DataFile + ".tmp", DataFile, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _ctx.Log($"Move: could not save: {ex.Message}"); }
    }

    // ---------- Windows ----------

    static TimeSpan IdleTime()
    {
        var info = new LastInput { Size = (uint)Marshal.SizeOf<LastInput>() };
        if (!GetLastInputInfo(ref info)) return TimeSpan.Zero;
        // unsigned, so that it stays right when the millisecond counter wraps round
        return TimeSpan.FromMilliseconds(unchecked((uint)Environment.TickCount - info.Time));
    }

    static bool IsWindowsQuiet() =>
        // 2 full-screen program, 3 full-screen game, 4 presentation mode, 6 quiet hours, 7 full-screen app
        SHQueryUserNotificationState(out int state) == 0 && state is 2 or 3 or 4 or 6 or 7;

    [StructLayout(LayoutKind.Sequential)] struct LastInput { public uint Size, Time; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput info);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);

    // ---------- settings and pictures ----------

    public override FrameworkElement CreateSettingsView(FeatureContext context)
    {
        var s = context.Settings.Get<MoveSettings>(MoveSettings.Section);
        void Save() => context.Settings.Save(MoveSettings.Section);
        return SettingsUi.Section("Move",
            SettingsUi.Slider("Suggest a walk after", 15, 90, 5, s.SitMinutes, v => $"{v:0} min", v => { s.SitMinutes = (int)v; Save(); }),
            SettingsUi.Slider("Walk length", 2, 15, 1, s.WalkMinutes, v => $"{v:0} min", v => { s.WalkMinutes = (int)v; Save(); }),
            SettingsUi.Toggle("Eye rest dot", s.EyeCue, v => { s.EyeCue = v; Save(); }, "A silent teal dot for 20 seconds: look at something far away."),
            SettingsUi.Slider("Eye rest every", 10, 40, 5, s.EyeMinutes, v => $"{v:0} min", v => { s.EyeMinutes = (int)v; Save(); }),
            new TextBlock
            {
                Text = "Sitting is judged from keyboard and mouse use, and video or calls in the program in front. Only daily totals are kept, on this computer. "
                     + "Suggestions wait while something is full screen, alerts are paused, or the jury is under 2 hours away. Windows' Focus sessions cannot be read.",
                TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 8, 0, 0),
            });
    }

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        static MoveActivity Make(int minutes)
        {
            var a = new MoveActivity(() => { }, () => { });
            a.Show(new MoveStatus(TimeSpan.FromMinutes(minutes), TimeSpan.FromMinutes(30)));
            return a;
        }
        yield return new DemoScene { Name = "move-compact", State = IslandState.Compact, Attached = Make(31), MorphFrom = IslandState.Idle };
        yield return new DemoScene { Name = "move-circle-music", State = IslandState.Compact, Attached = new SampleMusic(), Right = Make(30) };
        yield return new DemoScene { Name = "move-expanded", State = IslandState.Expanded, Attached = Make(34), MorphFrom = IslandState.Compact };
        yield return new DemoScene { Name = "move-eye-dot", State = IslandState.Idle, Indicator = Theme.Purple };
    }
}
