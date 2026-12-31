using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShourZnotch.Core;
using ShourZnotch.Features.Studio;

namespace ShourZnotch.Features.Move;

/// What the hover view shows.
public sealed record MoveStatus(TimeSpan Sitting, TimeSpan SitFor, string? Yesterday = null);

/// The walking figure with the minutes, once you have been sitting long enough.
sealed class MoveActivity : LiveActivity
{
    public const string Walk = "\uE805";
    static readonly Brush Tone = Theme.Freeze(Theme.Teal);

    readonly Action _snooze, _tookBreak;
    readonly List<Action> _views = new();
    MoveStatus _status = new(TimeSpan.Zero, TimeSpan.Zero);

    public MoveActivity(Action snooze, Action tookBreak) : base("move", "Time for a walk", 35)
    {
        _snooze = snooze;
        _tookBreak = tookBreak;
        Tint = Theme.Teal;
    }

    public override bool Unobtrusive => true;
    public override bool CircleOnly => true;
    public override Size ExpandedSize => new(371, _status.Yesterday == null ? 128 : 148);

    public void Show(MoveStatus? status)
    {
        if (status == null) { IsActive = false; return; }
        bool changed = status != _status;
        _status = status;
        if (changed) foreach (var update in _views) update();
        IsActive = true;
    }

    void Bind(Action update) { _views.Add(update); update(); }

    public static string Span(TimeSpan time) => time.TotalMinutes < 60 ? $"{(int)time.TotalMinutes} min" : $"{(int)time.TotalHours} h {time.Minutes} m";

    static string Short(TimeSpan time) => time.TotalMinutes < 100 ? $"{(int)time.TotalMinutes}m" : $"{(int)time.TotalHours}h";

    public override FrameworkElement CreateView(ViewSlot slot)
    {
        switch (slot)
        {
            case ViewSlot.Leading:
                return Theme.Icon(Walk, 18, Tone);
            case ViewSlot.Trailing:
            {
                var text = Theme.Number("", 14, FontWeights.SemiBold, Tone);
                Bind(() => text.Text = Short(_status.Sitting));
                return text;
            }
            case ViewSlot.Minimal:
            {
                var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                var icon = Theme.Icon(Walk, 14, Tone);
                var text = Theme.Number("", 9.5, FontWeights.SemiBold, Tone);
                text.HorizontalAlignment = HorizontalAlignment.Center;
                text.Margin = new Thickness(0, -1, 0, 0);
                stack.Children.Add(icon);
                stack.Children.Add(text);
                Bind(() => text.Text = Short(_status.Sitting));
                return stack;
            }
            default:
                return Expanded();
        }
    }

    FrameworkElement Expanded()
    {
        var root = new StackPanel { Margin = new Thickness(22, 16, 22, 12) };

        var now = Theme.Text("", 17, FontWeights.SemiBold);
        root.Children.Add(now.In(0));

        var bar = StudioUi.Bar(327, 6, 0, Tone);
        bar.Margin = new Thickness(0, 12, 0, 0);
        root.Children.Add(bar.In(1));
        var before = StudioUi.Secondary("", 12);
        before.Margin = new Thickness(0, 6, 0, 0);
        root.Children.Add(before.In(1));

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
        buttons.Children.Add(Theme.TextButton("Snooze 5 min", _snooze));
        var took = Theme.TextButton("I took a break", _tookBreak, Tone);
        took.Margin = new Thickness(8, 0, 0, 0);
        buttons.Children.Add(took);
        root.Children.Add(buttons.In(2));

        Bind(() =>
        {
            now.Text = $"Sitting {Span(_status.Sitting)}";
            before.Text = _status.Yesterday ?? "";
            before.Visibility = _status.Yesterday == null ? Visibility.Collapsed : Visibility.Visible;
            StudioUi.SetBar(bar, Math.Min(1, _status.Sitting / _status.SitFor), Tone);
        });
        return root;
    }
}
