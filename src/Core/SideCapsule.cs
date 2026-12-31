using System.Windows;
using System.Windows.Media;

namespace ShourZnotch.Core;

/// The capsule beside the island: the volume, shaped like the iPhone's slider, or a short note such as the name of
/// a USB device.
sealed class SideCapsule : FrameworkElement
{
    const double LevelWidth = 88, MaxText = 110, TextAt = 29;
    static readonly Brush Shell = Theme.Freeze(Color.FromArgb(0xD0, 0x1C, 0x1C, 0x1E)), Dark = Theme.Freeze(Color.FromRgb(0x1C, 0x1C, 0x1E));
    static readonly Brush Full = Theme.Freeze(Theme.Blue), Silent = Theme.Freeze(Theme.Red);
    static readonly Pen Outline = MakeOutline();
    static readonly Brush Pane = Theme.Freeze(Color.FromArgb(0x80, 0x14, 0x20, 0x24));
    bool _glass;

    public bool Glass { set { _glass = value; InvalidateVisual(); } }

    SideNote _note = new("");
    Spring _fill = new(0, Springs.Icon);
    Tween _drawn = new(1);
    // pushed up or down, it stretches that way and springs back; the sign is the direction, 0 is its own shape
    Spring _push = new(0, Springs.Swell);
    readonly ScaleTransform _stretch = new(1, 1);
    /// The kick of one push. It peaks near 0.8 of the most: 8 % wider, about the gap to the island.
    const double PushKick = 40;

    public double Drawn => _drawn.Value;

    public SideCapsule() { Width = LevelWidth; Height = 26; RenderTransform = _stretch; }

    /// The colour of the whole capsule: red when muted, blue when full. Null: a white fill as far as the level.
    public Brush? Whole => _note.Text != null ? null : _note.Muted ? Silent : _note.Level >= 0.995 ? Full : null;

    /// still: no drawing in or stretching, for "Reduce motion". A tick draws itself, and a push stretches, even on
    /// a capsule that is only now appearing.
    public void Show(SideNote note, bool snap, bool still = false)
    {
        _note = note;
        if (still) _push.Snap(0);
        // set, not added: a key that is held keeps it stretched and never further
        else if (note.Push != 0) _push.Velocity = note.Push > 0 ? PushKick : -PushKick;
        Stretch();
        if (note.Glyph == TickArt.Glyph && !still) { _drawn.Snap(0); _drawn.Start(1, TickArt.Seconds); }
        else _drawn.Snap(1);
        double level = double.IsFinite(note.Level) ? Math.Clamp(note.Level, 0, 1) : 0;
        if (snap) _fill.Snap(level); else _fill.Target = level;
        Width = note.Text == null ? LevelWidth : TextAt + Math.Min(MaxText, Words(note.Text).Width) + 11;
        InvalidateVisual();
    }

    public bool Step(double dt)
    {
        double before = _fill.Value, drawn = _drawn.Value;
        bool more = _fill.Step(dt, 0.001) | _drawn.Step(dt) | _push.Step(dt, 0.001);
        if (Math.Abs(_push.Value) > 1) { _push.Value = Math.Sign(_push.Value); _push.Velocity = 0; }
        Stretch();
        if (_fill.Value != before || _drawn.Value != drawn) InvalidateVisual();
        return more;
    }

    /// Only the drawing is scaled, never Width, which decides whether there is room for the capsule.
    void Stretch()
    {
        double much = Math.Abs(_push.Value);
        _stretch.ScaleX = 1 + 0.10 * much;
        _stretch.ScaleY = 1 - 0.05 * much;
        // held at the end it is pushed away from; the end only changes while it has its own shape
        if (much > 0) _stretch.CenterX = _push.Value > 0 ? 0 : Width;
        _stretch.CenterY = Height / 2;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double round = (Height - 1) / 2;
        var whole = Whole;
        dc.DrawRoundedRectangle(whole ?? (_glass ? Pane : Shell), _glass ? new Pen(IslandSurface.Rim, 1.2) : Outline,
            new Rect(0.5, 0.5, Width - 1, Height - 1), round, round);
        var icon = Formatted(_note.Glyph, Theme.Icons, FontWeights.Normal, 14);
        var at = new Point(9, (Height - icon.Height) / 2);
        if (_note.Text is { } text)
        {
            if (_note.Glyph == TickArt.Glyph) TickArt.Draw(dc, new Point(16, Height / 2), 6.5, _drawn.Value, Theme.Freeze(Theme.Green));
            else dc.DrawText(icon, at);
            var words = Words(text);
            dc.DrawText(words, new Point(TextAt, (Height - words.Height) / 2));
            return;
        }
        if (whole != null) { dc.DrawText(icon, at); return; }

        const double gap = 2;
        var inner = new Rect(gap, gap, Width - 2 * gap, Height - 2 * gap);
        double level = Math.Clamp(_fill.Value, 0, 1);
        double edge = inner.Left + level * inner.Width;
        dc.PushClip(new RectangleGeometry(inner, inner.Height / 2, inner.Height / 2));
        dc.DrawRectangle(Theme.Primary, null, new Rect(inner.Left, inner.Top, edge - inner.Left, inner.Height));
        dc.Pop();
        // the speaker is white off the fill and dark on it
        dc.PushClip(new RectangleGeometry(new Rect(edge, 0, Math.Max(0, Width - edge), Height)));
        dc.DrawText(icon, at);
        dc.Pop();
        icon.SetForegroundBrush(Dark);
        dc.PushClip(new RectangleGeometry(new Rect(0, 0, edge, Height)));
        dc.DrawText(icon, at);
        dc.Pop();
    }

    FormattedText Words(string text)
    {
        var words = Formatted(text, Theme.Body, FontWeights.SemiBold, 12.5);
        words.MaxTextWidth = MaxText;
        words.MaxLineCount = 1;
        words.Trimming = TextTrimming.CharacterEllipsis;
        return words;
    }

    FormattedText Formatted(string text, FontFamily font, FontWeight weight, double size) => new(text,
        System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
        new Typeface(font, FontStyles.Normal, weight, FontStretches.Normal), size, Theme.Primary, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    static Pen MakeOutline()
    {
        var pen = new Pen(Theme.Freeze(Color.FromArgb(0x59, 255, 255, 255)), 1);
        pen.Freeze();
        return pen;
    }
}
