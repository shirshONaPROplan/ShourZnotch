using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Studio;

/// One session as the island shows it.
public sealed record SessionRow(string Name, SessionState State, bool Failed, TimeSpan Time, int Agents = 0, string? Limit = null, string? Did = null, string? Doing = null, DateTime Seen = default);

/// The activity's mark: moving tiles while working; otherwise two eyes, red while it waits for the user,
/// green when done.
sealed class ClaudeIndicator : Grid
{
    double _size;
    SessionState? _shown;
    bool _resting;
    /// Which row of a list this is, so that two sessions at work do not move alike.
    public int Place { get; init; }
    double _drawn;

    public ClaudeIndicator(double size)
    {
        _size = size;
        Width = Height = size;
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Center;
    }

    /// size: smaller where a number stands under it.
    public void Show(SessionState state, double? size = null, bool failed = false, bool resting = false)
    {
        if (size is { } wanted) Width = Height = _size = wanted;
        if (state == _shown && _size == _drawn && resting == _resting) return;
        _shown = state;
        _resting = resting;
        _drawn = _size;
        Children.Clear();
        Children.Add(state switch
        {
            // at work: the moving tiles. Otherwise the eyes, whose colour says how things stand
            _ when resting => Mascot.Picture(Mascot.Rest, _size),
            SessionState.Working => new PixelMark(_size) { Place = Place },
            SessionState.Waiting => Mascot.Picture(Mascot.Needs, _size),
            _ => Mascot.Picture(failed ? Mascot.Needs : Mascot.Done, _size),
        });
    }
}

sealed class ClaudeActivity : LiveActivity
{
    const int MaxRows = 4;

    readonly Func<bool> _open;
    readonly List<Action> _views = new();
    IReadOnlyList<SessionRow> _rows = Array.Empty<SessionRow>();

    public ClaudeActivity(Func<bool> open) : base("claude", "Claude Code", 40)
    {
        _open = open;
        Tint = Theme.Terracotta;
    }

    public override CircleSide Side => CircleSide.Right;
    int Waiting => _rows.Count(r => r.State == SessionState.Waiting);
    IEnumerable<SessionRow> Working => _rows.Where(r => r.State == SessionState.Working);

    /// What the whole activity is doing: the most pressing of its sessions.
    SessionState State => _rows.Count == 0 ? SessionState.Working : _rows.Min(r => r.State);

    public override Size CompactSize => Waiting > 0 || _rows.Any(r => r.Agents > 0) ? new(270, Metrics.CompactHeight) : base.CompactSize;
    public override Size ExpandedSize => _rows.Count <= 1
        ? _rows is [{ State: SessionState.Working, Agents: 0 }] ? new(300, 66) : new(371, 84)
        : new(371, Math.Clamp(24 + Math.Min(_rows.Count, MaxRows) * 30 + (_rows.Count > MaxRows ? 16 : 0), 84, 160));
    public override bool Open() => _open();
    /// It waits in its small circle, so the pill keeps what it had; a question pulses there and keeps the circle.
    public override bool CircleOnly => true;
    public override bool Insists => State == SessionState.Waiting;

    const double PillWidth = 184;
    static readonly TimeSpan PillStays = TimeSpan.FromSeconds(4);
    string? _step;                      // what the pill says; kept to notice a new one
    bool _pill;
    DispatcherTimer? _shrink;

    public override double CircleWidth => _pill ? PillWidth : 0;

    /// The step worth a word: the one running, or the one just finished while Claude thinks.
    string? Step() => Working.MaxBy(r => r.Seen) is { } r
        ? r.Doing is null or "Thinking" ? r.Did ?? r.Doing : r.Doing
        : null;

    /// A new step draws the bubble out for a moment; true if its width changed.
    bool Announce()
    {
        var step = Waiting == 0 ? Step() : null;
        if (step == _step) return false;
        _step = step;
        bool was = _pill;
        _pill = step != null;
        _shrink?.Stop();
        if (_pill)
        {
            if (_shrink == null)
            {
                _shrink = new DispatcherTimer { Interval = PillStays };
                _shrink.Tick += (_, _) =>
                {
                    _shrink.Stop();
                    _pill = false;
                    foreach (var update in _views) update();
                    RaiseChanged();
                };
            }
            _shrink.Start();
        }
        return was != _pill;
    }

    public void Show(bool active, IReadOnlyList<SessionRow> rows)
    {
        if (!active)
        {
            _shrink?.Stop();
            (_pill, _step) = (false, null);          // the next session's first step is news again
            IsActive = false;
            return;
        }
        var size = (CompactSize, ExpandedSize, Priority);
        _rows = rows;
        bool drawn = Announce();
        Priority = rows.Count == 0 ? 5 : State == SessionState.Done ? 30 : 40;       // resting, it takes only a free place
        foreach (var update in _views) update();
        if (!IsActive) IsActive = true;
        else if (drawn || size != (CompactSize, ExpandedSize, Priority)) RaiseChanged();
    }

    void Bind(Action update) { _views.Add(update); update(); }

    static string Minutes(TimeSpan time) => time.TotalHours < 1 ? $"{(int)time.TotalMinutes} min" : StudioUi.Duration(time);

    static string Words(SessionRow r) => r.State switch
    {
        SessionState.Waiting => "needs you",
        SessionState.Working => r.Agents > 0 ? $"{AgentCount(r.Agents)} working, {Minutes(r.Time)}" : $"working, {Minutes(r.Time)}",
        _ => r.Limit is { } l ? (l.Length > 0 ? $"limit, back {l}" : "usage limit") : r.Failed ? "stopped" : "finished",
    };

    static string AgentCount(int n) => n == 1 ? "1 agent" : $"{n} agents";

    /// The pill while working: how many agents are at work, otherwise for how long Claude has worked.
    string Busy()
    {
        var working = Working.ToList();
        if (working.Count == 0) return "";
        int agents = working.Sum(r => r.Agents);
        return agents > 0 ? AgentCount(agents) : Short(working.Max(r => r.Time));
    }

    public override FrameworkElement CreateView(ViewSlot slot)
    {
        switch (slot)
        {
            case ViewSlot.Leading:
            {
                var mark = new ClaudeIndicator(19);
                Bind(() => mark.Show(State));
                return mark;
            }
            case ViewSlot.Minimal:
            {
                // the circle: the mark, and under it how many agents are at work (white), or how many sessions
                // are waiting for an answer (orange)
                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var mark = new ClaudeIndicator(20) { HorizontalAlignment = HorizontalAlignment.Center };
                var count = Theme.Number("", 11, FontWeights.Bold);
                count.HorizontalAlignment = HorizontalAlignment.Center;
                count.Margin = new Thickness(0, -1, 0, -1);
                stack.Children.Add(mark);
                stack.Children.Add(count);
                // drawn out: the mark, the step and how long, on one line
                var line = new DockPanel { Width = PillWidth, LastChildFill = true };
                var small = new PixelMark(18) { Margin = new Thickness(10, 0, 7, 0) };
                DockPanel.SetDock(small, Dock.Left);
                var time = Theme.Number("", 11, FontWeights.Normal, Theme.Secondary);
                time.Margin = new Thickness(6, 0, 12, 0);
                time.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(time, Dock.Right);
                var says = Theme.Text("", 12.5, FontWeights.SemiBold);
                says.VerticalAlignment = VerticalAlignment.Center;
                says.TextTrimming = TextTrimming.CharacterEllipsis;
                line.Children.Add(small);
                line.Children.Add(time);
                line.Children.Add(says);
                var both = new Grid { Children = { stack, line } };
                Bind(() =>
                {
                    // the one coming in fades up, so the mark does not seem to jump while the width moves
                    var coming = _pill ? (FrameworkElement)line : stack;
                    if (coming.Visibility != Visibility.Visible && both.IsLoaded)
                        coming.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(220)));
                    stack.Visibility = _pill ? Visibility.Collapsed : Visibility.Visible;
                    line.Visibility = _pill ? Visibility.Visible : Visibility.Collapsed;
                    if (_pill && Working.MaxBy(r => r.Seen) is { } latest)
                    {
                        // the words and the time belong to the same session
                        small.Doing = latest.Doing;
                        says.Text = _step ?? "";
                        time.Text = Short(latest.Time);
                    }
                    int agents = Waiting > 0 ? Waiting : Working.Sum(r => r.Agents);
                    // at a usage limit the circle shows the time it lifts
                    var back = State == SessionState.Done ? _rows.Select(r => r.Limit).FirstOrDefault(l => !string.IsNullOrEmpty(l)) : null;
                    var under = back != null ? back.Replace("am", "").Replace("pm", "") : agents > 0 ? agents.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
                    mark.Show(State, under.Length > 0 ? 16 : 20, _rows.Any(r => r.Failed), _rows.Count == 0);
                    count.Text = under;
                    count.Foreground = Waiting > 0 ? StudioUi.Orange : back != null ? StudioUi.Terracotta : Theme.Primary;
                    count.Visibility = under.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                });
                return both;
            }
            case ViewSlot.Trailing:
            {
                var text = Theme.Number("", 13, FontWeights.SemiBold, StudioUi.Terracotta);
                Bind(() =>
                {

                    text.Foreground = State == SessionState.Waiting ? StudioUi.Orange : StudioUi.Terracotta;
                    text.Text = State switch
                    {
                        SessionState.Waiting => $"{Waiting} waiting",
                        SessionState.Working => Busy(),
                        _ => "done",
                    };
                });
                return text;
            }
            default:
            {
                var root = new Grid { Margin = new Thickness(22, 0, 22, 0) };
                string? shown = null;
                Bind(() =>
                {
                    var says = string.Join("|", _rows.Select(r => $"{r.Name}/{r.Failed}/{Words(r)}" + (_rows.Count == 1 ? $"/{r.Did}/{r.Doing}" : "")));
                    if (says == shown) return;
                    shown = says;
                    Fill(root);
                });
                return root;
            }
        }
    }

    static string Short(TimeSpan time) => time.TotalHours < 1 ? $"{(int)time.TotalMinutes}m" : $"{(int)time.TotalHours}h";

    /// One session: its name large, what it is doing underneath. Several: one line each.
    readonly Dictionary<(string, int), ClaudeIndicator> _rowMarks = new();

    void Fill(Grid root)
    {
        if (_rows.Count == 1 && _rows[0] is { State: SessionState.Working, Agents: 0 } only)
        {
            // kept while the session works, so that the mark runs on and only new words rise into place
            if (root.Children.Count != 1 || root.Children[0] is not ClaudeThinking steps)
            {
                root.Children.Clear();
                root.Children.Add(steps = new ClaudeThinking());
            }
            steps.Show(only.Did, only.Doing ?? "Working");
            return;
        }

        root.Children.Clear();
        if (_rows.Count == 0)
        {
            var rest = Theme.Text("Claude is resting", 14, FontWeights.SemiBold);
            rest.HorizontalAlignment = HorizontalAlignment.Center;
            rest.VerticalAlignment = VerticalAlignment.Center;
            root.Children.Add(rest);
            return;
        }
        if (_rows.Count == 1)
        {
            var row = _rows[0];
            var line = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            var mark = new ClaudeIndicator(28) { Margin = new Thickness(0, 0, 16, 0) };
            mark.Show(row.State, failed: row.Failed);
            DockPanel.SetDock(mark, Dock.Left);
            line.Children.Add(mark);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(Theme.Text(row.Name, 16, FontWeights.SemiBold));
            var words = Words(row);
            var second = StudioUi.Secondary(row.State == SessionState.Working && row.Agents > 0 ? words
                : "Claude " + (row.State == SessionState.Waiting ? "needs you" : words.Replace("working", "is working")), 13);
            second.Margin = new Thickness(0, 2, 0, 0);
            text.Children.Add(second);
            line.Children.Add(text);
            root.Children.Add(line);
            return;
        }

        var list = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        int place = 0;
        var kept = _rowMarks.ToDictionary(m => m.Key, m => m.Value);
        _rowMarks.Clear();
        foreach (var row in _rows.Take(MaxRows))
        {
            var line = new DockPanel { Height = 30 };
            // the same mark for the same row as before, so that finished tiles do not land all over again
            var key = (row.Name, place);
            if (!kept.TryGetValue(key, out var mark)) mark = new ClaudeIndicator(16) { Margin = new Thickness(0, 0, 10, 0), Place = place };
            place++;
            (mark.Parent as Panel)?.Children.Remove(mark);
            _rowMarks[key] = mark;
            mark.Show(row.State, failed: row.Failed);
            DockPanel.SetDock(mark, Dock.Left);
            line.Children.Add(mark);
            var state = StudioUi.Secondary(Words(row), 12);
            if (row.State == SessionState.Waiting) state.Foreground = StudioUi.Orange;
            state.Margin = new Thickness(10, 0, 0, 0);
            DockPanel.SetDock(state, Dock.Right);
            line.Children.Add(state);
            line.Children.Add(Theme.Text(row.Name, 13.5, FontWeights.SemiBold));
            list.Children.Add(line);
        }
        if (_rows.Count > MaxRows) list.Children.Add(StudioUi.Secondary($"and {_rows.Count - MaxRows} more", 11.5));
        root.Children.Add(list);
    }
}
