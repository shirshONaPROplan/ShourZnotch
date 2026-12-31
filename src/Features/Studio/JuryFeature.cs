using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Studio;

/// Counts down to the jury date you set.
public sealed class JuryFeature : IslandFeature
{
    const string AlertKey = "jury";

    FeatureContext? _ctx;
    JuryActivity? _activity;
    DispatcherTimer? _timer;
    Action<string>? _settingsChanged;
    TimeChangedHandlers? _clockHandlers;
    bool _saving;

    // test seam
    internal Func<DateTime> Now = () => DateTime.Now;

    public override string Id => "jury";
    public override string Name => "Jury countdown";
    public override string Description => "Counts down to your jury or submission date and reminds you as it gets close.";
    public override int Order => 140;

    sealed record TimeChangedHandlers(EventHandler Time, PowerModeChangedEventHandler Power);

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        _activity = new JuryActivity();
        context.Activities.Register(_activity);
        _timer = new DispatcherTimer(DispatcherPriority.Normal, context.Dispatcher);
        _timer.Tick += (_, _) => Log.Try("jury countdown", Tick);
        _settingsChanged = section => { if (section == JurySettings.Section && !_saving) Tick(); };
        context.Settings.Changed += _settingsChanged;
        _clockHandlers = new TimeChangedHandlers(
            (_, _) => context.Ui(Tick),
            (_, e) => { if (e.Mode == PowerModes.Resume) context.Ui(Tick); });
        SystemEvents.TimeChanged += _clockHandlers.Time;
        SystemEvents.PowerModeChanged += _clockHandlers.Power;
        Tick();
    }

    public override void Stop()
    {
        if (_clockHandlers != null)
        {
            SystemEvents.TimeChanged -= _clockHandlers.Time;
            SystemEvents.PowerModeChanged -= _clockHandlers.Power;
            _clockHandlers = null;
        }
        if (_ctx != null && _settingsChanged != null) _ctx.Settings.Changed -= _settingsChanged;
        _settingsChanged = null;
        _timer?.Stop(); _timer = null;
        _ctx?.Activities.Dismiss(AlertKey);
        if (_activity != null) _ctx?.Activities.Unregister(_activity);
        _activity = null;
        _ctx = null;
    }

    void Tick()
    {
        if (_ctx == null || _activity == null || _timer == null) return;
        _timer.Stop();
        var s = _ctx.Settings.Get<JurySettings>(JurySettings.Section);
        var target = JuryClock.Target(s);
        if (target == null) { _activity.Show(null); return; }

        var now = Now();
        var due = JuryClock.Due(s, now, out bool changed);
        if (changed)
        {
            _saving = true;
            try { _ctx.Settings.Save(JurySettings.Section); }
            finally { _saving = false; }
        }

        var left = target.Value - now;
        var title = Titled(s);
        _activity.Show(JuryClock.Visible(left, s.ShowDays) ? new JuryStatus(title, target.Value, left, s.ShowDays) : null);
        if (due != null)
        {
            _ctx.Log($"Jury countdown: reminder {due}");
            _ctx.Activities.Post(Reminder(due, title, target.Value));
        }
        if (left <= TimeSpan.Zero) return;       // over: nothing more to do until the date changes

        // wake on the next full minute
        var wait = TimeSpan.FromSeconds(60 - now.Second) - TimeSpan.FromMilliseconds(now.Millisecond - 50);
        _timer.Interval = wait;
        _timer.Start();
    }

    static string Titled(JurySettings s) => string.IsNullOrWhiteSpace(s.Title) ? "Jury" : s.Title.Trim();

    static IslandAlert Reminder(string key, string title, DateTime target)
    {
        var (headline, detail) = key switch
        {
            "7d" => ($"{title} in 7 days", StudioUi.DateWords(target)),
            "3d" => ($"{title} in 3 days", StudioUi.DateWords(target)),
            "24h" => ($"{title} in 24 hours", StudioUi.DateWords(target)),
            "3h" => ($"{title} in 3 hours", StudioUi.DateWords(target)),
            _ => ("Good luck", $"It is time for: {title}"),
        };
        bool near = key is "24h" or "3h";
        return new IslandAlert
        {
            Key = AlertKey,
            Shape = AlertShape.Expanded,
            Size = new Size(371, 84),
            Duration = TimeSpan.FromSeconds(8),
            Priority = 50,
            Tint = near ? Theme.Orange : Theme.Purple,
            Expanded = () => StudioUi.IconRow(key == JuryClock.Zero ? "\uE73E" : "\uE787", near ? StudioUi.Orange : JuryActivity.Purple, headline, detail),
        };
    }

    public override FrameworkElement CreateSettingsView(FeatureContext context)
    {
        var s = context.Settings.Get<JurySettings>(JurySettings.Section);
        void Save() => context.Settings.Save(JurySettings.Section);

        var status = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 8, 0, 0) };
        void Status()
        {
            if (s.Date == null) status.Text = "No date set, so nothing is shown.";
            else if (JuryClock.Target(s) is not { } target) status.Text = "Type the time like 9:00, 14:30 or 2 pm.";
            else if (target <= DateTime.Now) status.Text = $"{StudioUi.DateWords(target)} has passed.";
            else status.Text = $"Counting down to {StudioUi.DateWords(target)}. It appears in the island {s.ShowDays} days before.";
        }

        var title = new TextBox { Text = s.Title, Width = 220, MaxLength = 24 };
        title.LostFocus += (_, _) => { if (title.Text != s.Title) { s.Title = title.Text; Save(); Status(); } };
        var date = new DatePicker { SelectedDate = s.Date, Width = 220 };
        date.SelectedDateChanged += (_, _) => { s.Date = date.SelectedDate; Save(); Status(); };
        var time = new TextBox { Text = s.Time, Width = 220 };
        void CommitTime() { if (time.Text != s.Time) { s.Time = time.Text; Save(); Status(); } }
        time.LostFocus += (_, _) => CommitTime();
        time.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) CommitTime(); };

        var clear = new Button { Content = "Clear the date", HorizontalAlignment = HorizontalAlignment.Left, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 8, 0, 0) };
        clear.Click += (_, _) => date.SelectedDate = null;
        Status();

        return SettingsUi.Section("Your date",
            SettingsUi.Row("Title", title),
            SettingsUi.Row("Date", date),
            SettingsUi.Row("Time", time),
            SettingsUi.Slider("Show from this many days before", 1, 90, 1, s.ShowDays, v => $"{v:0} days", v => { s.ShowDays = (int)v; Save(); Status(); }),
            status,
            clear);
    }

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        var target = new DateTime(2027, 1, 8, 9, 0, 0);
        JuryActivity Make(TimeSpan left)
        {
            var a = new JuryActivity();
            a.Show(new JuryStatus("Studio jury", target, left, 30));
            return a;
        }
        var far = new TimeSpan(12, 5, 20, 0);
        yield return new DemoScene { Name = "jury-12d-compact", State = IslandState.Compact, Attached = Make(far) };
        yield return new DemoScene { Name = "jury-12d-expanded", State = IslandState.Expanded, Attached = Make(far), MorphFrom = IslandState.Compact };
        yield return new DemoScene { Name = "jury-31h-compact", State = IslandState.Compact, Attached = Make(TimeSpan.FromHours(31.5)) };
        yield return new DemoScene { Name = "jury-31h-expanded", State = IslandState.Expanded, Attached = Make(TimeSpan.FromHours(31.5)) };
        yield return new DemoScene { Name = "jury-20min-compact", State = IslandState.Compact, Attached = Make(TimeSpan.FromMinutes(20)) };
        yield return new DemoScene { Name = "jury-20min-expanded", State = IslandState.Expanded, Attached = Make(TimeSpan.FromMinutes(20)) };
        yield return new DemoScene { Name = "jury-alert-3d", State = IslandState.AlertExpanded, Alert = Reminder("3d", "Studio jury", target), MorphFrom = IslandState.Idle };
        yield return new DemoScene { Name = "jury-alert-3h", State = IslandState.AlertExpanded, Alert = Reminder("3h", "Studio jury", target) };
        yield return new DemoScene { Name = "jury-alert-goodluck", State = IslandState.AlertExpanded, Alert = Reminder(JuryClock.Zero, "Studio jury", target) };
    }
}

sealed record JuryStatus(string Title, DateTime Target, TimeSpan Left, int ShowDays);

sealed class JuryActivity : LiveActivity
{
    public static readonly Brush Purple = Theme.Freeze(Theme.Purple);

    JuryStatus? _status;
    readonly List<Action<JuryStatus>> _views = new();

    public JuryActivity() : base("jury", "Jury countdown", 10) => Tint = Theme.Purple;

    public override Size ExpandedSize => new(371, 120);

    /// Null = not shown.
    public void Show(JuryStatus? status)
    {
        if (status == null) { IsActive = false; return; }
        _status = status;
        Title = status.Title;
        foreach (var update in _views) update(status);
        IsActive = true;
    }

    void Bind(Action<JuryStatus> update)
    {
        _views.Add(update);
        if (_status != null) update(_status);
    }

    FrameworkElement Ring(double size)
    {
        var grid = new Grid { Width = size, Height = size };
        grid.Children.Add(Theme.Ring(size, 3, 1, Theme.Fill));
        var ring = Theme.Ring(size, 3, 1, Purple);
        grid.Children.Add(ring);
        Bind(s => Theme.SetRing(ring, size, 3, JuryClock.Share(s.Left, s.ShowDays)));
        return grid;
    }

    public override FrameworkElement CreateView(ViewSlot slot)
    {
        switch (slot)
        {
            case ViewSlot.Leading: return Ring(20);
            case ViewSlot.Minimal: return Ring(24);
            case ViewSlot.Trailing:
            {
                var text = Theme.Number("", 14, FontWeights.SemiBold, Purple);
                Bind(s => text.Text = JuryClock.Compact(s.Left));
                return text;
            }
        }

        var root = new StackPanel { Margin = new Thickness(24, 14, 24, 0) };
        var head = new DockPanel();
        var date = StudioUi.Secondary("");
        date.Margin = new Thickness(10, 2, 0, 0);
        DockPanel.SetDock(date, Dock.Right);
        head.Children.Add(date);
        var title = Theme.Text("", 16, FontWeights.SemiBold);
        head.Children.Add(title);
        root.Children.Add(head.In(0));

        var numbers = new System.Windows.Controls.Primitives.UniformGrid { Columns = 3, Margin = new Thickness(0, 6, 0, 0) };
        (TextBlock Value, TextBlock Label) Column(string label)
        {
            var column = new StackPanel();
            var value = Theme.Number("", 30, FontWeights.SemiBold, Purple);
            var name = StudioUi.Secondary(label);
            value.HorizontalAlignment = name.HorizontalAlignment = HorizontalAlignment.Center;
            column.Children.Add(value);
            column.Children.Add(name);
            numbers.Children.Add(column);
            return (value, name);
        }
        var days = Column("days");
        var hours = Column("hours");
        var minutes = Column("minutes");
        root.Children.Add(numbers.In(1));

        Bind(s =>
        {
            var (d, h, m) = JuryClock.Parts(s.Left);
            title.Text = s.Title;
            date.Text = StudioUi.DateWords(s.Target);
            days.Value.Text = d.ToString(); days.Label.Text = d == 1 ? "day" : "days";
            hours.Value.Text = h.ToString(); hours.Label.Text = h == 1 ? "hour" : "hours";
            minutes.Value.Text = m.ToString(); minutes.Label.Text = m == 1 ? "minute" : "minutes";
        });
        return root;
    }
}
