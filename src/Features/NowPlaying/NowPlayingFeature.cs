using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using ShourZnotch.Core;
using ShourZnotch.Features.Audio;

namespace ShourZnotch.Features.NowPlaying;

/// Settings section "nowplaying".
public sealed class NowPlayingSettings
{
    public const string Section = "nowplaying";

    public bool PreferSpotify { get; set; } = true;
    public bool HideWhilePlayerInFront { get; set; } = true;
    /// Off: the bars are Spotify green for Spotify. On: they take the album art's colour, as for other players.
    public bool ArtColourForSpotify { get; set; }
    /// Seconds the music stays after pausing; 0 = never leaves.
    public int KeepAfterPauseSeconds { get; set; } = 30;
}

/// Decides what the island shows from what Windows says is playing, and carries the controls back.
public sealed class NowPlayingFeature : IslandFeature, IPlayerCommands
{
    /// Tests only: media sessions this returns false for are ignored.
    internal Func<string, bool>? SessionFilter = null;
    /// Tests only: stands in for the sound meter.
    internal Func<float>? PeakOverride = null;

    FeatureContext? _context;
    NowPlayingSettings _settings = new();
    NowPlayingModel _model = new();
    NowPlayingActivity? _activity;
    MediaService? _media;
    AudioService? _audio;
    SoundBands? _bands;
    MediaState? _state;

    bool _inFront, _seenPlaying, _expired, _artWaited;
    string _modelTrack = "";
    readonly HashSet<string> _noSeek = new();
    (bool Value, DateTime Until)? _expectPlaying, _expectShuffle;

    DispatcherTimer? _frontDelay, _pause, _artWait, _confirm;

    public override string Id => "music";
    public override string Name => "Now playing";
    public override string Description => "Shows the song that is playing, with controls, like the iPhone.";
    public override int Order => 10;

    internal NowPlayingActivity? Activity => _activity;
    internal NowPlayingModel Model => _model;
    internal MediaService? Media => _media;
    internal bool PauseCounting => _pause?.IsEnabled == true;
    internal SoundBands? Bands => _bands;

    public override void Start(FeatureContext context)
    {
        _context = context;
        _settings = context.Settings.Get<NowPlayingSettings>(NowPlayingSettings.Section);
        Calm.Follow(context.Settings);
        _audio = AudioService.Acquire(context);
        _model = new NowPlayingModel();
        _state = null;
        _modelTrack = "";
        _inFront = _seenPlaying = _expired = _artWaited = false;
        _expectPlaying = _expectShuffle = null;

        _frontDelay = Timer(0.25, () => { _frontDelay!.Stop(); _inFront = InFrontNow(); Evaluate(); });
        _pause = Timer(30, OnPauseElapsed);
        _artWait = Timer(0.6, () => { _artWait!.Stop(); _artWaited = true; Evaluate(); });
        _confirm = Timer(1.25, OnConfirmElapsed);

        Func<float>? peak = PeakOverride ?? (_audio == null ? null : () => _audio?.Peak ?? -1);
        _bands = PeakOverride == null ? new SoundBands(context.Log) : null;     // it listens only while the bars move
        _activity = new NowPlayingActivity(_model, this, peak, () => _context?.Island.HoldOpen(), () => _context?.Island.OpenPanel(), _bands);
        context.Activities.Register(_activity);

        if (_audio != null)
        {
            _model.OutputName = _audio.GetOutputs().FirstOrDefault(o => o.IsDefault)?.Name ?? "";
            _audio.DefaultOutputChanged += OnOutput;
        }
        context.Foreground.Changed += OnForeground;
        context.Island.StateChanged += OnIslandState;
        context.Settings.Changed += OnSettings;

        MediaService? media = null;
        media = new MediaService(state => context.Ui(() => { if (ReferenceEquals(media, _media)) OnState(state); }), context.Log)
        {
            PreferSpotify = _settings.PreferSpotify,
            SessionFilter = SessionFilter,
        };
        _media = media;
        media.Start();
    }

    static DispatcherTimer Timer(double seconds, Action tick)
    {
        var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(seconds) };
        timer.Tick += (_, _) => tick();
        return timer;
    }

    public override void Stop()
    {
        foreach (var timer in new[] { _frontDelay, _pause, _artWait, _confirm }) timer?.Stop();
        _media?.Dispose();
        _media = null;
        if (_context != null)
        {
            _context.Foreground.Changed -= OnForeground;
            _context.Island.StateChanged -= OnIslandState;
            _context.Settings.Changed -= OnSettings;
            if (_activity != null) _context.Activities.Unregister(_activity);
            if (_audio != null)
            {
                _audio.DefaultOutputChanged -= OnOutput;
                AudioService.Release(_context);
            }
        }
        _bands?.Dispose();
        _bands = null;
        _audio = null; _activity = null; _context = null; _state = null;
    }

    // ---------- what is playing ----------

    void OnState(MediaState? state)
    {
        if (_activity == null) return;
        var previous = _state;
        _state = state;
        if (state == null)
        {
            _seenPlaying = _expired = false;
            _expectPlaying = _expectShuffle = null;
            _pause!.Stop(); _artWait!.Stop();
            Evaluate();
            return;
        }

        bool sameApp = previous?.AppId == state.AppId;
        if (!sameApp)
        {
            _seenPlaying = _expired = false;
            _expectPlaying = _expectShuffle = null;
            _frontDelay!.Stop();
            _inFront = InFrontNow();
        }
        bool newTrack = previous == null || previous.TrackKey != state.TrackKey;
        if (newTrack)
        {
            _artWaited = false;
            _artWait!.Stop();
            _pause!.Stop();             // skipping while paused gives the music its full time again
        }

        Fill(state);
        Evaluate();
        if (newTrack && previous != null && _activity.IsActive) _activity.Peek();
    }

    /// Copies a media state into the model, keeping what the user just asked for until the player catches up.
    void Fill(MediaState state)
    {
        var model = _model;
        if (state.TrackKey != _modelTrack)
        {
            _modelTrack = state.TrackKey;
            model.Track++;
            model.ForgetSeek();
        }
        bool playing = Expected(ref _expectPlaying, state.Playing);
        model.Title = state.Title.Length > 0 ? state.Title : "Playing";
        model.Artist = state.Artist;
        model.Art = state.Art;
        model.Duration = state.Duration;
        model.Rate = state.Rate;
        if (playing == state.Playing)
        {
            model.Anchor = state.Anchor;
            model.AnchorUtc = state.AnchorUtc;
        }
        model.Playing = playing;
        model.Shuffle = Expected(ref _expectShuffle, state.Shuffle);
        model.CanToggle = state.CanToggle;
        model.CanNext = state.CanNext;
        model.CanPrevious = state.CanPrevious;
        model.CanShuffle = state.CanShuffle;
        model.Seekable = state.CanSeek || !_noSeek.Contains(state.AppId);
        model.BarColour = Colour(state, model.BarColour);
        model.Notify();
        _activity?.SetTint(model.BarColour);
    }

    Color Colour(MediaState state, Color current)
    {
        bool spotify = MediaService.IsSpotify(state.AppId);
        if (spotify && !_settings.ArtColourForSpotify) return Theme.SpotifyGreen;
        if (state.ArtPending) return current;
        return state.ArtColour ?? (spotify ? Theme.SpotifyGreen : Colors.White);
    }

    static bool Expected(ref (bool Value, DateTime Until)? expected, bool reported)
    {
        if (expected is not { } e) return reported;
        if (reported != e.Value && DateTime.UtcNow < e.Until) return e.Value;
        expected = null;
        return reported;
    }

    // ---------- shown or not ----------

    void Evaluate()
    {
        if (_context == null || _activity == null) return;
        bool show = false;
        if (_state is { } state && (state.Title.Length > 0 || _model.Playing))
        {
            if (_model.Playing)
            {
                _seenPlaying = true;
                _expired = false;
                _pause!.Stop();
                show = true;
            }
            else if (_settings.KeepAfterPauseSeconds <= 0)
            {
                _pause!.Stop();
                show = true;
            }
            else if (_seenPlaying && !_expired)
            {
                if (!_pause!.IsEnabled)
                {
                    _pause.Interval = TimeSpan.FromSeconds(_settings.KeepAfterPauseSeconds);
                    _pause.Start();
                }
                show = true;
            }

            // step aside while the player itself is in front, but never out from under an open island
            if (show && _settings.HideWhilePlayerInFront && _inFront
                && !(_activity.IsActive && _context.Island.State == IslandState.Expanded))
                show = false;

            // on first appearance give the picture a moment, so that the placeholder does not fly in
            if (show && !_activity.IsActive && state.ArtPending && _model.Art == null && !_artWaited)
            {
                if (!_artWait!.IsEnabled) _artWait.Start();
                show = false;
            }
        }
        _activity.Show(show);
    }

    void OnPauseElapsed()
    {
        _pause!.Stop();
        // stays while the user is looking at it
        if (_activity is { IsActive: true } && (_context?.Island.State == IslandState.Expanded || _activity.PointerOnIsland))
        {
            _pause.Interval = TimeSpan.FromSeconds(2);
            _pause.Start();
            return;
        }
        _expired = true;
        Evaluate();
    }

    bool InFrontNow() => _state != null && _context != null && PlayerWindows.IsInFront(_state.AppId, _context.Foreground.ProcessName);

    void OnForeground(object? sender, EventArgs e)
    {
        _frontDelay!.Stop();
        if (InFrontNow() != _inFront) _frontDelay.Start();
    }

    // posted: this can be raised from inside the island's own update
    void OnIslandState(object? sender, EventArgs e) => _context?.Ui(Evaluate);

    void OnOutput(string name)
    {
        _bands?.Restart();
        _model.OutputName = name;
        _model.Notify();
    }

    void OnSettings(string section)
    {
        if (section != NowPlayingSettings.Section || _media == null) return;
        _media.PreferSpotify = _settings.PreferSpotify;
        _media.Schedule();
        _pause!.Stop();
        _expired = false;
        if (_state != null) Fill(_state);
        Evaluate();
    }

    void OnConfirmElapsed()
    {
        _confirm!.Stop();
        // whatever the player has not confirmed by now did not happen
        _expectPlaying = _expectShuffle = null;
        if (_state == null) return;
        Fill(_state);
        Evaluate();
    }

    void ExpectConfirmation()
    {
        _confirm!.Stop();
        _confirm.Start();
    }

    // ---------- controls ----------

    public void TogglePlay()
    {
        if (_state == null || _media == null || !_model.CanToggle) return;
        bool playing = !_model.Playing;
        _model.Anchor = _model.Position;
        _model.AnchorUtc = DateTime.UtcNow;
        _model.Playing = playing;
        _expectPlaying = (playing, DateTime.UtcNow.AddSeconds(1.2));
        _model.Notify();
        Evaluate();
        ExpectConfirmation();
        _ = _media.TogglePlayPause();
    }

    public void Next() => _ = _media?.Next();

    public void Previous() => _ = _media?.Previous();

    public void ToggleShuffle()
    {
        if (_state == null || _media == null || !_model.CanShuffle) return;
        _model.Shuffle = !_model.Shuffle;
        _expectShuffle = (_model.Shuffle, DateTime.UtcNow.AddSeconds(1.2));
        _model.Notify();
        ExpectConfirmation();
        _ = _media.SetShuffle(_model.Shuffle);
    }

    public async void Seek(TimeSpan position)
    {
        if (_state is not { } state || _media is not { } media) return;
        _model.ShowSeek(position);
        _model.Notify();
        bool ok = await media.Seek(position);
        if (ok || !ReferenceEquals(media, _media)) return;
        // refused: a player that also says it cannot seek is not asked again
        _model.ForgetSeek();
        if (!state.CanSeek) _noSeek.Add(state.AppId);
        _model.Seekable = state.CanSeek;
        _model.Notify();
    }

    public bool Open() => _state != null && _context != null && PlayerWindows.Open(_state.AppId, _context.Log);

    public IReadOnlyList<AudioOutput> Outputs() => _audio?.GetOutputs() ?? Array.Empty<AudioOutput>();

    public void SelectOutput(string id)
    {
        if (_audio != null && !_audio.SetDefaultOutput(id)) OpenSoundSettings();
    }

    public void OpenSoundSettings()
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true })?.Dispose(); }
        catch (Exception ex) { _context?.Log($"media: could not open sound settings: {ex.Message}"); }
    }

    public double? NudgeVolume(int notches)
    {
        if (_audio is not { HasDevice: true }) return null;
        double level = Math.Clamp(_audio.Volume + 0.02 * notches, 0, 1);
        _audio.Volume = level;
        return level;
    }

    // ---------- settings and samples ----------

    public override FrameworkElement CreateSettingsView(FeatureContext context)
    {
        var s = context.Settings.Get<NowPlayingSettings>(NowPlayingSettings.Section);
        void Save() => context.Settings.Save(NowPlayingSettings.Section);
        int[] keep = { 10, 30, 120, 0 };
        var panel = new StackPanel();
        panel.Children.Add(SettingsUi.Toggle("Prefer Spotify", s.PreferSpotify, v => { s.PreferSpotify = v; Save(); },
            "When more than one program has music, show Spotify."));
        panel.Children.Add(SettingsUi.Toggle("Hide while the player is in front", s.HideWhilePlayerInFront, v => { s.HideWhilePlayerInFront = v; Save(); },
            "The music moves into the island when you leave Spotify. Not used for web browsers."));
        panel.Children.Add(SettingsUi.Choice("After pausing, keep it for", new[] { "10 seconds", "30 seconds", "2 minutes", "Always" },
            Math.Max(0, Array.IndexOf(keep, s.KeepAfterPauseSeconds)), i => { if (i >= 0) { s.KeepAfterPauseSeconds = keep[i]; Save(); } }));
        panel.Children.Add(SettingsUi.Choice("Bar colour for Spotify", new[] { "Spotify green", "Match album art" },
            s.ArtColourForSpotify ? 1 : 0, i => { s.ArtColourForSpotify = i == 1; Save(); },
            "Other players always use the album art's colour."));
        panel.Children.Add(new TextBlock
        {
            Text = "The bars move with all sound from your computer, not only the music. There is no like button: Windows does not offer one.",
            TextWrapping = TextWrapping.Wrap, Opacity = 0.65, FontSize = 12, Margin = new Thickness(0, 8, 0, 0),
        });
        return panel;
    }

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        static NowPlayingModel Model(string title, string artist, BitmapOrNone art, bool playing = true) => new()
        {
            Title = title, Artist = artist, Art = art.Style is { } style ? DemoArt.Make(style) : null, Playing = playing,
            Frozen = true, Anchor = TimeSpan.FromSeconds(100), Duration = TimeSpan.FromSeconds(200),
            BarColour = Theme.SpotifyGreen, OutputName = "Speakers",
        };
        static NowPlayingActivity Music(NowPlayingModel model)
        {
            var activity = new NowPlayingActivity(model, null, null);
            activity.Show(true);
            return activity;
        }
        DemoScene Scene(string name, IslandState state, NowPlayingActivity music, IslandState? from = null, Color? dot = null) =>
            new() { Name = name, State = state, Attached = music, MorphFrom = from, Indicator = dot };

        NowPlayingModel Usual(bool playing = true) => Model("Sample Track", "Sample Artist", new(0), playing);

        yield return Scene("music-compact", IslandState.Compact, Music(Usual()));
        yield return Scene("music-enter", IslandState.Compact, Music(Usual()), IslandState.Idle);
        yield return Scene("music-expanded", IslandState.Expanded, Music(Usual()), IslandState.Compact);

        var paused = Usual(false);
        paused.Shuffle = true;
        yield return Scene("music-paused", IslandState.Expanded, Music(paused));
        yield return Scene("music-paused-compact", IslandState.Compact, Music(Usual(false)));

        var longTitle = Model("A Sample Track With A Very Long Title That Cannot Possibly Fit", "A Sample Artist With A Long Name And Friends", new(1));
        longTitle.Anchor = TimeSpan.FromSeconds(3725); longTitle.Duration = TimeSpan.FromSeconds(4390);
        yield return Scene("music-long-title", IslandState.Expanded, Music(longTitle));

        var bare = Model("Track Without A Picture", "Some Player", new(null));
        bare.BarColour = Colors.White; bare.CanShuffle = false; bare.OutputName = "Headphones";
        yield return Scene("music-no-art", IslandState.Expanded, Music(bare), IslandState.Compact);

        var coloured = Model("Sample Track", "Another Player", new(1));
        coloured.BarColour = ArtColor.From(DemoArt.Make(1)) ?? Colors.White;
        yield return Scene("music-art-colour", IslandState.Compact, Music(coloured));

        var outputs = Music(Usual());
        outputs.SamplePicker = new AudioOutput[]
        {
            new("1", "Speakers (Sample Audio)", true), new("2", "Headphones (Sample Wireless Audio)", false), new("3", "Monitor with a rather long device name (Sample HD Audio)", false),
        };
        yield return Scene("music-outputs", IslandState.Expanded, outputs);

        yield return new DemoScene { Name = "music-circle", State = IslandState.Compact, Attached = new OtherSample(), Right = Music(Usual()), MorphFrom = IslandState.Idle };
        yield return Scene("music-mic", IslandState.Compact, Music(Usual()), dot: Theme.Orange);
    }

    /// null style = no picture.
    readonly record struct BitmapOrNone(int? Style);

    /// Something with a higher priority, so that a sample can show the music in the small circle.
    sealed class OtherSample : LiveActivity
    {
        public OtherSample() : base("music-sample-other", "Sample", 80) => IsActive = true;

        public override FrameworkElement CreateView(ViewSlot slot) => slot == ViewSlot.Trailing
            ? Theme.Number("12:00", 14, FontWeights.SemiBold)
            : Theme.Icon("\uE916", 16);
    }
}
