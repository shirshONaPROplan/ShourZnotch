using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using ShourZnotch.Core;
using ShourZnotch.Features.Audio;

namespace ShourZnotch.Features.NowPlaying;

/// The expanded view without the art and the waveform (those are shared elements in the layer above).
/// The host owns Opacity and RenderTransform of the direct children, so each holds an inner canvas of our own.
sealed class NowPlayingView : Canvas
{
    const double ViewWidth = 371, ViewHeight = 204, TrackStart = 60;

    readonly NowPlayingModel _model;
    readonly IPlayerCommands? _commands;
    readonly Func<IDisposable?> _hold;

    readonly Canvas _header = new(), _progress = new(), _controls = new(), _pickerHost = new();
    readonly TextSwap _title, _artist;
    readonly TextBlock _volume = Theme.Number("", 15, FontWeights.Normal, Theme.Secondary);
    readonly TextBlock _elapsed = Theme.Number("0:00", 11.5, FontWeights.Medium, Theme.Secondary);
    readonly TextBlock _total = Theme.Number("0:00", 11.5, FontWeights.Medium, Theme.Secondary);
    readonly Scrubber _scrubber = new();
    readonly ControlButton _shuffle, _previous, _play, _next, _output;
    readonly TextBlock _shuffleIcon = Theme.Icon("\uE8B1", 20);
    readonly TextBlock _outputIcon = Theme.Icon(AudioGlyphs.Speaker, 20);
    readonly Ellipse _shuffleDot = new() { Width = 4, Height = 4 };
    readonly DispatcherTimer _clock = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(250) };
    readonly DispatcherTimer _volumeShown = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1.2) };
    readonly DispatcherTimer _picked = new(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(400) };
    readonly Motion _pickerMotion;
    OutputPicker? _picker;
    bool _pickerOpen;
    int _track;

    public NowPlayingView(NowPlayingModel model, IPlayerCommands? commands, Func<IDisposable?> hold, Action? openPanel = null)
    {
        _model = model;
        _commands = commands;
        _hold = hold;
        _track = model.Track;
        Width = ViewWidth; Height = ViewHeight;

        // ---- title and artist ----
        var header = Inner(_header, 0);
        _title = new TextSwap(model.Title, text => new Marquee(text, 215, 16, FontWeights.SemiBold, Theme.Primary));
        _artist = new TextSwap(model.Artist, text =>
        {
            var line = Theme.Text(text, 15, FontWeights.Normal, Theme.Secondary);
            line.Width = 215;
            return line;
        });
        Put(header, _title, 94, 28);
        Put(header, _artist, 94, 50);
        _volume.Visibility = Visibility.Hidden;
        _volume.Width = 215;
        Put(header, _volume, 94, 50);

        // the way to the clipboard, shelf, timers and the rest while music has the island
        var more = new ControlButton(Theme.Icon("\uF0E2", 15, Theme.Secondary), 32, "Clipboard, shelf, timers and more", () => openPanel?.Invoke());
        Put(header, more.Button, 338 - 16, 68 - 16);      // centred under the waveform

        // ---- progress ----
        var progress = Inner(_progress, 1);
        Put(progress, _elapsed, 20, 98);
        _total.Width = 60; _total.TextAlignment = TextAlignment.Right;
        Put(progress, _total, 291, 98);
        Put(progress, _scrubber, TrackStart - Scrubber.Side, 106 - 14);
        _scrubber.CanDrag = () => commands != null && model.Seekable && model.Duration > TimeSpan.Zero;
        _scrubber.Hold = () => _hold();
        _scrubber.Dragged = f => _elapsed.Text = NowPlayingModel.Time(model.Duration * f);
        _scrubber.Released = f => commands?.Seek(model.Duration * f);

        // ---- controls ----
        var controls = Inner(_controls, 2);
        _shuffle = new ControlButton(_shuffleIcon, 40, "Shuffle", () => commands?.ToggleShuffle());
        _previous = new ControlButton(ControlButton.Skip(false), 40, "Previous", () => commands?.Previous());
        _play = new ControlButton(new PlayPauseIcon(model), 44, "Play or pause", () => commands?.TogglePlay());
        _next = new ControlButton(ControlButton.Skip(true), 40, "Next", () => commands?.Next());
        _output = new ControlButton(_outputIcon, 40, "Sound output", OpenPicker);
        Put(controls, _shuffle.Button, 42 - 20, 157 - 20);
        Put(controls, _previous.Button, 118 - 20, 157 - 20);
        Put(controls, _play.Button, 185.5 - 22, 157 - 22);
        Put(controls, _next.Button, 253 - 20, 157 - 20);
        Put(controls, _output.Button, 329 - 20, 157 - 20);
        _shuffleDot.IsHitTestVisible = false;
        Put(controls, _shuffleDot, 40, 171);

        _pickerHost.Visibility = Visibility.Collapsed;
        Children.Add(_pickerHost.In(1));
        _pickerMotion = new Motion(this, StepPicker);

        _clock.Tick += (_, _) => RefreshTime();
        _volumeShown.Tick += (_, _) => HideVolume();
        _picked.Tick += (_, _) => ClosePicker();
        Loaded += (_, _) => { RefreshTime(); _clock.Start(); };
        Unloaded += (_, _) =>
        {
            if (IsLoaded) return;
            _clock.Stop();
            HideVolume();
            _picked.Stop();
            _pickerOpen = false;
            _pickerMotion.Finish();
        };
        model.Changed += Refresh;
        Refresh();
    }

    Canvas Inner(Canvas group, int stagger)
    {
        var inner = new Canvas { Width = ViewWidth, Height = ViewHeight };
        group.Children.Add(inner);
        Children.Add(group.In(stagger));
        return inner;
    }

    static void Put(Canvas canvas, UIElement element, double x, double y)
    {
        SetLeft(element, x); SetTop(element, y);
        canvas.Children.Add(element);
    }

    void Refresh()
    {
        _title.Set(_model.Title);
        _artist.Set(_model.Artist);
        if (_track != _model.Track)
        {
            _track = _model.Track;
            _scrubber.Glide();
        }
        RefreshTime();

        _play.SetUsable(_model.CanToggle);
        _previous.SetUsable(_model.CanPrevious);
        _next.SetUsable(_model.CanNext);
        _shuffle.SetUsable(_model.CanShuffle);

        bool on = _model.Shuffle && _model.CanShuffle;
        var accent = Theme.Freeze(_model.BarColour);
        _shuffleIcon.Foreground = on ? accent : Theme.Primary;
        _shuffleDot.Fill = accent;
        _shuffleDot.Visibility = on ? Visibility.Visible : Visibility.Hidden;

        _outputIcon.Text = AudioGlyphs.ForDevice(_model.OutputName);
    }

    void RefreshTime()
    {
        if (_scrubber.Dragging) return;
        var duration = _model.Duration;
        var at = _model.Position;
        bool known = duration > TimeSpan.Zero;
        var elapsed = NowPlayingModel.Time(at);
        var total = known ? NowPlayingModel.Time(duration) : "--:--";
        // "1:02:05" is wider than "1:40", so the track gives up a little room on both sides
        double inset = duration.TotalHours >= 1 ? 10 : 0;
        _scrubber.Track = Scrubber.FullTrack - 2 * inset;
        SetLeft(_scrubber, TrackStart + inset - Scrubber.Side);
        if (_elapsed.Text != elapsed) _elapsed.Text = elapsed;
        if (_total.Text != total) _total.Text = total;
        _scrubber.Show(known ? at / duration : 0, known);
    }

    // ---------- volume by wheel ----------

    public void ShowVolume(double level)
    {
        _volume.Text = $"Volume {Math.Round(level * 100)}%";
        _volume.Visibility = Visibility.Visible;
        _artist.Visibility = Visibility.Hidden;
        _volumeShown.Stop();
        _volumeShown.Start();
    }

    void HideVolume()
    {
        _volumeShown.Stop();
        _volume.Visibility = Visibility.Hidden;
        _artist.Visibility = Visibility.Visible;
    }

    // ---------- output picker ----------

    public bool PickerOpen => _pickerOpen;

    public void ScrollPicker(int steps) => _picker?.Scroll(steps);

    void OpenPicker()
    {
        var outputs = _commands?.Outputs();
        if (outputs == null || outputs.Count == 0) { _commands?.OpenSoundSettings(); return; }
        ShowPicker(outputs);
    }

    /// Also used by sample scenes, with made-up devices.
    public void ShowPicker(IReadOnlyList<AudioOutput> outputs)
    {
        if (_picker == null)
        {
            _picker = new OutputPicker(ClosePicker, Choose);
            _pickerHost.Children.Add(_picker);
        }
        HideVolume();
        _picker.Show(outputs);
        _pickerOpen = true;
        _pickerMotion.Start(0.2);
    }

    void Choose(AudioOutput output)
    {
        _picker?.Tick(output.Id);
        _commands?.SelectOutput(output.Id);
        _picked.Stop();
        _picked.Start();
    }

    void ClosePicker()
    {
        _picked.Stop();
        if (!_pickerOpen) return;
        _pickerOpen = false;
        _pickerMotion.Start(0.2);
    }

    /// Cross-fade between the normal rows and the device list.
    void StepPicker(double t)
    {
        double p = Motion.EaseOut(t);
        double picker = _pickerOpen ? p : 1 - p;
        foreach (var group in new[] { _header, _progress, _controls })
        {
            var inner = (Canvas)group.Children[0];
            inner.Opacity = 1 - picker;
            inner.Visibility = picker >= 1 ? Visibility.Hidden : Visibility.Visible;
            inner.IsHitTestVisible = !_pickerOpen;
        }
        _pickerHost.Visibility = picker <= 0 ? Visibility.Collapsed : Visibility.Visible;
        if (_picker == null) return;
        _picker.Opacity = picker;
        _picker.IsHitTestVisible = _pickerOpen;
        _picker.RenderTransform = picker >= 1 || Calm.On ? Transform.Identity : new TranslateTransform(0, 6 * (1 - picker));
    }
}
