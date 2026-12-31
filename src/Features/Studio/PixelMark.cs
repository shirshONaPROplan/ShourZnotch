using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Studio;

/// Nine soft tiles that move while Claude works, a different move and colour for each kind of job. While it only
/// thinks, or nothing more is known, the four take turns.
sealed class PixelMark : FrameworkElement
{
    const double Turn = 2.4, Melt = 0.3;          // seconds each move lasts, and to change to the next
    // sweeping arrow (reading), falling diagonal (thinking), rising diagonal (making), ripple (anything else)
    static readonly Color[] Colours =
        { Color.FromRgb(0xF0, 0x95, 0x4A), Color.FromRgb(0x73, 0x7C, 0xF5), Color.FromRgb(0xF0, 0x84, 0xAE), Color.FromRgb(0xF0, 0x95, 0x4A) };

    readonly DispatcherTimer _timer = new(DispatcherPriority.Render);
    double _time;

    /// What is going on now; null or "Thinking": the moves take turns.
    public string? Doing { get; set; }
    /// Which of several marks on screen this is: each starts on another move, a little out of step.
    public int Place { get; init; }
    internal double Clock => _time + Place * (Turn + 0.37);

    public PixelMark(double size)
    {
        Width = Height = size;
        VerticalAlignment = VerticalAlignment.Center;
        if (ShourZnotch.Features.NowPlaying.Calm.On) return;          // "Reduce motion": the tiles hold still
        _timer.Tick += (_, _) =>
        {
            _time = (double)Stopwatch.GetTimestamp() / Stopwatch.Frequency;
            bool battery = global::System.Windows.Forms.SystemInformation.PowerStatus.PowerLineStatus == global::System.Windows.Forms.PowerLineStatus.Offline;
            _timer.Interval = TimeSpan.FromMilliseconds(battery || Decor.Light ? 50 : 33);     // slow tiles need no more
            InvalidateVisual();
        };
        _timer.Interval = TimeSpan.FromMilliseconds(15);
        Decor.Animate(this, _timer, inLightMode: true);
    }

    // made once each and reused: eighteen new ones a frame is work for nothing
    static readonly Dictionary<Color, Brush> Made = new();

    static Brush Brush(byte alpha, Color colour)
    {
        var wanted = Color.FromArgb((byte)(alpha | 7), (byte)(colour.R | 7), (byte)(colour.G | 7), (byte)(colour.B | 7));
        if (!Made.TryGetValue(wanted, out var brush))
        {
            if (Made.Count > 2000) Made.Clear();
            Made[wanted] = brush = Theme.Freeze(wanted);
        }
        return brush;
    }

    static double Lit(int move, int x, int y, double t) => move switch
    {
        0 => Math.Abs(y - 1) <= x ? Math.Max(0, Math.Cos((x - t * 4) * 1.3)) : 0,
        1 => x == y ? 0.55 + 0.45 * Math.Sin(t * 6 - x) : Math.Abs(x - y) == 1 ? 0.25 : 0,
        2 => x + y == 2 ? 0.55 + 0.45 * Math.Sin(t * 6 - x) : x + y == 3 ? 0.2 : 0,
        _ => 0.45 + 0.55 * Math.Max(0, Math.Sin(t * 5 - (x + y) * 0.8)),
    };

    protected override void OnRender(DrawingContext dc)
    {
        int? fixedMove = Doing switch
        {
            null or "Thinking" => null,
            "Reading file" or "Searching" or "Searching the web" => 0,
            "Editing file" or "Running command" => 2,
            _ => 3,
        };
        double now = Clock, at = now / Turn;
        int move = fixedMove ?? (int)(at % 4), next = fixedMove ?? (move + 1) % 4;
        double mix = fixedMove != null ? 0 : Math.Clamp((at % 1 * Turn - (Turn - Melt)) / Melt, 0, 1);
        var (a, b) = (Colours[move], Colours[next]);
        var colour = Color.FromRgb((byte)(a.R + (b.R - a.R) * mix), (byte)(a.G + (b.G - a.G) * mix), (byte)(a.B + (b.B - a.B) * mix));

        double tile = Width * 0.28, gap = Width * 0.045, left = (Width - 3 * tile - 2 * gap) / 2;
        for (int y = 0; y < 3; y++)
        for (int x = 0; x < 3; x++)
        {
            double lit = Lit(move, x, y, now) * (1 - mix) + Lit(next, x, y, now) * mix;
            var at0 = new Point(left + x * (tile + gap), left + y * (tile + gap));
            if (lit > 0.3)          // a soft halo round a lit tile
                dc.DrawRoundedRectangle(Brush((byte)(70 * lit), colour), null,
                    new Rect(at0.X - gap, at0.Y - gap, tile + 2 * gap, tile + 2 * gap), tile * 0.4, tile * 0.4);
            dc.DrawRoundedRectangle(Brush((byte)(255 * Math.Max(0.07, lit)), colour), null,
                new Rect(at0.X, at0.Y, tile, tile), tile * 0.22, tile * 0.22);
        }
    }
}

/// What the open card holds while Claude works: the step just done in grey, and under it the mark and the step now.
sealed class ClaudeThinking : System.Windows.Controls.StackPanel
{
    readonly System.Windows.Controls.TextBlock _did = Theme.Text("", 11, FontWeights.Normal, Theme.Secondary);
    readonly System.Windows.Controls.TextBlock _doing = Theme.Text("", 13.5, FontWeights.SemiBold);
    readonly PixelMark _mark = new(18);

    public ClaudeThinking()
    {
        VerticalAlignment = VerticalAlignment.Center;
        _did.HorizontalAlignment = HorizontalAlignment.Center;
        _did.TextTrimming = TextTrimming.CharacterEllipsis;
        var row = new System.Windows.Controls.StackPanel
            { Orientation = System.Windows.Controls.Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
        _mark.Margin = new Thickness(0, 1, 8, 0);
        row.Children.Add(_mark);
        row.Children.Add(_doing);
        Children.Add(_did);
        Children.Add(row);
    }

    internal (string Did, string Doing) Says => (_did.Text, _doing.Text);

    public void Show(string? did, string doing)
    {
        _mark.Doing = doing;
        _did.Visibility = string.IsNullOrEmpty(did) ? Visibility.Collapsed : Visibility.Visible;
        var changed = new List<FrameworkElement>();
        if (_did.Text != (did ?? "")) { _did.Text = did ?? ""; changed.Add(_did); }
        if (_doing.Text != doing) { _doing.Text = doing; changed.Add(_doing); }
        if (IsLoaded && changed.Count > 0) Arrive.Run(changed);      // the new words rise into place
    }
}
