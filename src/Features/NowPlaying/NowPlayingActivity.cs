using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShourZnotch.Core;
using ShourZnotch.Features.Audio;

namespace ShourZnotch.Features.NowPlaying;

/// The music in the island. The art and the bars are single elements that travel between compact and expanded.
sealed class NowPlayingActivity : LiveActivity
{
    public override bool ShowsTime => true;

    readonly NowPlayingModel _model;
    readonly IPlayerCommands? _commands;
    readonly Func<IDisposable?> _hold;
    readonly ArtView _art;
    readonly Waveform _wave;
    readonly SharedElement[] _shared;
    NowPlayingView? _view;
    /// Set by sample scenes so that the picker is showing from the start.
    public IReadOnlyList<AudioOutput>? SamplePicker;

    readonly Action? _openPanel;

    public NowPlayingActivity(NowPlayingModel model, IPlayerCommands? commands, Func<float>? peak, Func<IDisposable?>? hold = null, Action? openPanel = null, ISoundBands? bands = null)
        : base("music", "Now playing", 60)
    {
        _openPanel = openPanel;
        _model = model;
        _commands = commands;
        _hold = hold ?? (() => null);
        Tint = model.BarColour;
        _art = new ArtView(model);
        _wave = new Waveform(model, peak, bands);
        _shared = new[]
        {
            new SharedElement
            {
                Key = "art", Element = _art, NaturalSize = new Size(60, 60), ClipToRadius = true,
                PoseFor = (state, look, body) => state switch
                {
                    IslandState.Compact when look == IslandLook.Pill => new ElementPose(body.Width - body.Height + 5.5, 5.5, body.Height - 11, body.Height - 11, (body.Height - 11) / 2),
                    IslandState.Compact => new ElementPose(body.Width - body.Height + 2, 5, body.Height - 10, body.Height - 10, 6),
                    IslandState.Expanded => new ElementPose(20, 20, 60, 60, 18),
                    _ => null,
                },
            },
            new SharedElement
            {
                // round the round art of the closed pill only: the open card has its own progress bar
                Key = "ring", Element = new SongRing(model, 60, 4), NaturalSize = new Size(60, 60),
                PoseFor = (state, look, body) => state == IslandState.Compact && look == IslandLook.Pill
                    ? new ElementPose(body.Width - body.Height + 3, 3, body.Height - 6, body.Height - 6, (body.Height - 6) / 2)
                    : null,
            },
            new SharedElement
            {
                Key = "wave", Element = _wave, NaturalSize = new Size(26, 20),
                PoseFor = (state, look, body) => state switch
                {
                    IslandState.Compact => new ElementPose(body.Width - body.Height - 24.5, (body.Height - 17) / 2, 22, 17),
                    IslandState.Expanded => new ElementPose(body.Width - 46, 30, 26, 20),
                    _ => null,
                },
            },
        };
    }

    public override Size ExpandedSize => new(371, 204);
    public override IReadOnlyList<SharedElement> SharedElements => _shared;

    public Waveform Wave => _wave;
    public NowPlayingView? View => _view;

    public override FrameworkElement CreateView(ViewSlot slot)
    {
        switch (slot)
        {
            case ViewSlot.Expanded:
                _view = new NowPlayingView(_model, _commands, _hold, _openPanel);
                if (SamplePicker != null) _view.ShowPicker(SamplePicker);
                return _view;
            case ViewSlot.Minimal:
                return new MinimalArt(_model);
            default:
                // compact is made of the two shared elements only
                return new Border { Width = 1, Height = 1 };
        }
    }

    public override bool Open() => _commands?.Open() ?? false;
    /// Only the album art: the space around the buttons does nothing.
    public override bool OpensAt(Point card) => card.X is >= 20 and <= 80 && card.Y is >= 20 and <= 80;

    public override bool OnWheel(int delta, bool horizontal, IslandState state)
    {
        if (_commands == null) return false;
        if (horizontal)
        {
            if (delta > 0) _commands.Next(); else _commands.Previous();
            return true;
        }
        if (state != IslandState.Expanded || _view == null) return false;
        if (_view.PickerOpen)
        {
            _view.ScrollPicker(delta > 0 ? -1 : 1);
            return true;                        // never let the wheel open the panel from the device list
        }
        if (!_art.IsMouseOver) return false;
        if (_commands.NudgeVolume(Math.Sign(delta)) is not { } level) return false;
        _view.ShowVolume(level);
        return true;
    }

    /// True while the pointer is on the island window (the paused timeout waits for it to leave).
    public bool PointerOnIsland => (_art.IsLoaded && Window.GetWindow(_art) is { IsMouseOver: true });

    public void Show(bool show) => IsActive = show;

    public void SetTint(Color tint)
    {
        if (tint == Tint) return;
        Tint = tint;
        RaiseChanged();
    }

    public void Peek() => RequestPeek();
}
