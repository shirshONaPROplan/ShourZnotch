using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Media.Control;
using Windows.Storage.Streams;
using Session = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using Manager = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager;

namespace ShourZnotch.Features.NowPlaying;

/// An immutable picture of the chosen media session.
sealed record MediaState
{
    public required string AppId { get; init; }
    public string Title { get; init; } = "";
    public string Artist { get; init; } = "";
    public bool Playing { get; init; }
    /// Elapsed time at AnchorUtc; it moves on by Rate while playing.
    public TimeSpan Anchor { get; init; }
    public DateTime AnchorUtc { get; init; }
    public double Rate { get; init; } = 1;
    public TimeSpan Duration { get; init; }
    public bool Shuffle { get; init; }
    public bool CanToggle { get; init; }
    public bool CanNext { get; init; }
    public bool CanPrevious { get; init; }
    public bool CanShuffle { get; init; }
    public bool CanSeek { get; init; }
    public BitmapSource? Art { get; init; }
    public Color? ArtColour { get; init; }
    /// The new track's picture has not arrived yet (Art may still be the old one).
    public bool ArtPending { get; init; }

    public string TrackKey => AppId + "\n" + Title + "\n" + Artist;

    public TimeSpan PositionAt(DateTime utc)
    {
        var at = Anchor;
        if (Playing) at += (utc - AnchorUtc) * Rate;
        if (at < TimeSpan.Zero) return TimeSpan.Zero;
        return Duration > TimeSpan.Zero && at > Duration ? Duration : at;
    }
}

/// Reads Windows' media sessions (what the volume pop-up shows) and sends the controls.
/// Everything here runs on worker threads; Changed is raised on one of them.
sealed class MediaService : IDisposable
{
    static readonly TimeSpan CallLimit = TimeSpan.FromSeconds(3);

    readonly Action<MediaState?> _changed;
    readonly Action<string> _log;
    readonly SemaphoreSlim _gate = new(1, 1);
    readonly global::System.Threading.Timer _debounce, _heartbeat;
    readonly List<Session> _watched = new();
    Manager? _manager;
    Session? _session;
    MediaState? _state;
    int _scheduled;
    volatile bool _resubscribe = true, _mediaDirty = true, _disposed;

    // position bookkeeping
    (DateTimeOffset, TimeSpan) _stamp;

    // track and art bookkeeping
    int _generation;
    string _track = "";
    BitmapSource? _art;
    Color? _artColour;
    string? _artHash;
    bool _artPending;
    DateTime _emptySince;

    /// Tests only: sessions this returns false for do not exist.
    public Func<string, bool>? SessionFilter;
    public bool PreferSpotify = true;

    public MediaService(Action<MediaState?> changed, Action<string> log)
    {
        _changed = changed;
        _log = log;
        _debounce = new global::System.Threading.Timer(_ => _ = RefreshAsync(), null, Timeout.Infinite, Timeout.Infinite);
        _heartbeat = new global::System.Threading.Timer(_ => Schedule(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start() => Task.Run(async () =>
    {
        try
        {
            _manager = await Manager.RequestAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
            if (_disposed) return;
            _manager.SessionsChanged += OnSessions;
            _manager.CurrentSessionChanged += OnCurrent;
            _heartbeat.Change(5000, 5000);
            Schedule();
        }
        catch (Exception ex) { _log($"media: not available: {ex.Message}"); }
    });

    public static bool IsSpotify(string appId) => appId.Contains("spotify", StringComparison.OrdinalIgnoreCase);

    void OnSessions(Manager sender, SessionsChangedEventArgs args) { _resubscribe = true; Schedule(); }
    void OnCurrent(Manager sender, CurrentSessionChangedEventArgs args) => Schedule();
    void OnMedia(Session sender, MediaPropertiesChangedEventArgs args) { _mediaDirty = true; Schedule(); }
    void OnPlayback(Session sender, PlaybackInfoChangedEventArgs args) => Schedule();
    void OnTimeline(Session sender, TimelinePropertiesChangedEventArgs args) => Schedule();

    /// Many events arrive together; one read 80 ms after the first is enough.
    public void Schedule(int delay = 80)
    {
        if (_disposed || Interlocked.Exchange(ref _scheduled, 1) == 1) return;
        try { _debounce.Change(delay, Timeout.Infinite); } catch (ObjectDisposedException) { }
    }

    static bool Playing(Session s)
    {
        try { return s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
        catch { return false; }
    }

    static string Id(Session s)
    {
        try { return s.SourceAppUserModelId ?? ""; }
        catch { return ""; }
    }

    List<Session> Sessions()
    {
        var all = _manager!.GetSessions().ToList();
        if (SessionFilter != null) all.RemoveAll(s => !SessionFilter(Id(s)));
        return all;
    }

    /// Spotify if it is playing, else whatever is playing, else what was just paused, else Spotify.
    Session? Pick(List<Session> sessions)
    {
        if (sessions.Count == 0) return null;
        // the object Windows gives, not a match by id: a browser can have several sessions under one id
        var current = _manager!.GetCurrentSession();
        if (current != null && SessionFilter != null && !SessionFilter(Id(current))) current = null;
        var spotify = PreferSpotify ? sessions.Find(s => IsSpotify(Id(s))) : null;

        if (spotify != null && Playing(spotify)) return spotify;
        if (current != null && Playing(current)) return current;
        if (sessions.Find(Playing) is { } playing) return playing;
        if (_state != null && sessions.Find(s => Id(s) == _state.AppId) is { } last) return last;
        return spotify ?? current ?? sessions[0];
    }

    void Watch(List<Session> sessions)
    {
        _resubscribe = false;
        Unwatch();
        foreach (var s in sessions)
        {
            try
            {
                s.MediaPropertiesChanged += OnMedia;
                s.PlaybackInfoChanged += OnPlayback;
                s.TimelinePropertiesChanged += OnTimeline;
                _watched.Add(s);
            }
            catch (Exception ex) { _log($"media: {ex.Message}"); _resubscribe = true; }
        }
    }

    void Unwatch()
    {
        foreach (var s in _watched)
        {
            try
            {
                s.MediaPropertiesChanged -= OnMedia;
                s.PlaybackInfoChanged -= OnPlayback;
                s.TimelinePropertiesChanged -= OnTimeline;
            }
            catch { /* the player has gone */ }
        }
        _watched.Clear();
    }

    async Task RefreshAsync()
    {
        Interlocked.Exchange(ref _scheduled, 0);
        if (_disposed || _manager == null) return;
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed) return;
            var sessions = Sessions();
            if (_resubscribe) Watch(sessions);
            var session = Pick(sessions);
            _session = session;
            if (session == null)
            {
                Forget();
                Publish(null);
                return;
            }
            await Read(session).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // every call can fail while a player is closing; look again in a moment
            _log($"media: read failed: {ex.Message}");
            _resubscribe = true;
            _ = Task.Delay(1000).ContinueWith(_ => Schedule(), TaskScheduler.Default);
        }
        finally { _gate.Release(); }
    }

    void Forget()
    {
        _generation++;
        _track = "";
        _art = null; _artHash = null; _artColour = null; _artPending = false;
        _stamp = default;
    }

    async Task Read(Session session)
    {
        var appId = Id(session);
        bool sameApp = _state != null && _state.AppId == appId;
        bool dirty = _mediaDirty;
        _mediaDirty = false;

        var info = session.GetPlaybackInfo();
        var timeline = session.GetTimelineProperties();
        var props = await session.TryGetMediaPropertiesAsync().AsTask().WaitAsync(CallLimit).ConfigureAwait(false);
        var title = props?.Title ?? "";
        var artist = props?.Artist ?? "";

        // players can report an empty title for a moment between two tracks
        if (title.Length == 0 && sameApp && _state!.Title.Length > 0)
        {
            var now0 = DateTime.UtcNow;
            if (_emptySince == default) _emptySince = now0;
            if (now0 - _emptySince < TimeSpan.FromMilliseconds(500))
            {
                title = _state.Title;
                artist = _state.Artist;
                _ = Task.Delay(520).ContinueWith(_ => Schedule(), TaskScheduler.Default);
            }
        }
        else _emptySince = default;

        var key = appId + "\n" + title + "\n" + artist;
        bool newTrack = key != _track;
        if (newTrack)
        {
            _track = key;
            _generation++;
            if (!sameApp) { _art = null; _artHash = null; _artColour = null; }
            _artPending = title.Length > 0;
            if (_artPending) _ = LoadArtAsync(session, _generation, props);
            else { _art = null; _artHash = null; _artColour = null; }
        }
        else if (dirty && !_artPending && title.Length > 0)
            _ = LoadArtAsync(session, _generation, props, onlyOnce: true);    // the picture may have arrived late

        bool playing = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
        double rate = info.PlaybackRate is { } r && r > 0 ? r : 1;
        var duration = timeline.EndTime - timeline.StartTime;
        if (duration < TimeSpan.Zero) duration = TimeSpan.Zero;

        // the timeline is only updated now and then, so keep our own anchor for counting onwards
        var now = DateTime.UtcNow;
        var anchor = sameApp ? _state!.Anchor : TimeSpan.Zero;
        var anchorUtc = sameApp ? _state!.AnchorUtc : now;
        var stamp = (timeline.LastUpdatedTime, timeline.Position);
        var updated = timeline.LastUpdatedTime.Year < 2000 ? now : timeline.LastUpdatedTime.UtcDateTime;
        if (updated > now) updated = now;
        bool stale = newTrack && sameApp && now - updated > TimeSpan.FromSeconds(1.5);

        if (!sameApp || (stamp != _stamp && !stale))
        {
            anchor = timeline.Position - timeline.StartTime;
            anchorUtc = timeline.LastUpdatedTime.Year < 2000 ? now : updated;
        }
        else if (newTrack)
        {
            anchor = TimeSpan.Zero;      // the player has not sent the new track's time yet
            anchorUtc = now;
        }
        else if (playing != _state!.Playing)
        {
            // paused: freeze where we had counted to. Resumed: count on from there.
            anchor = _state.PositionAt(now);
            anchorUtc = now;
        }
        _stamp = stamp;
        if (anchor < TimeSpan.Zero) anchor = TimeSpan.Zero;

        var controls = info.Controls;
        Publish(new MediaState
        {
            AppId = appId,
            Title = title,
            Artist = artist,
            Playing = playing,
            Anchor = anchor,
            AnchorUtc = anchorUtc,
            Rate = rate,
            Duration = duration,
            Shuffle = info.IsShuffleActive == true,
            CanToggle = controls.IsPlayPauseToggleEnabled || controls.IsPlayEnabled || controls.IsPauseEnabled,
            CanNext = controls.IsNextEnabled,
            CanPrevious = controls.IsPreviousEnabled,
            CanShuffle = controls.IsShuffleEnabled,
            CanSeek = controls.IsPlaybackPositionEnabled,
            Art = _art,
            ArtColour = _artColour,
            ArtPending = _artPending,
        });
    }

    void Publish(MediaState? state)
    {
        if (_disposed || Equals(state, _state)) return;
        _state = state;
        _changed(state);
    }

    /// Looks at once, then after 300, 600 and 900 ms: players often announce a track before its picture is ready.
    /// Until then the old picture stays; with nothing after 600 ms the placeholder is shown.
    async Task LoadArtAsync(Session session, int generation, GlobalSystemMediaTransportControlsSessionMediaProperties? props, bool onlyOnce = false)
    {
        try
        {
            var oldHash = _artHash;
            bool found = false;
            for (int attempt = 0; attempt < (onlyOnce ? 1 : 4); attempt++)
            {
                if (attempt > 0)
                {
                    await Task.Delay(300).ConfigureAwait(false);
                    if (generation != _generation || _disposed) return;
                    props = await session.TryGetMediaPropertiesAsync().AsTask().WaitAsync(CallLimit).ConfigureAwait(false);
                }
                var bytes = await ThumbnailAsync(props?.Thumbnail).ConfigureAwait(false);
                if (generation != _generation || _disposed) return;

                if (bytes != null)
                {
                    var hash = Convert.ToHexString(SHA1.HashData(bytes));
                    if (hash != _artHash)
                    {
                        var art = Decode(bytes);
                        if (art != null)
                        {
                            var colour = ArtColor.From(art);
                            await Apply(generation, () => { _art = art; _artHash = hash; _artColour = colour; _artPending = false; }).ConfigureAwait(false);
                            return;
                        }
                    }
                    else
                    {
                        found = true;
                        // the same picture as before (same album, or not replaced yet): keep it and look again
                        if (_artPending) await Apply(generation, () => _artPending = false).ConfigureAwait(false);
                        if (hash != oldHash) return;
                    }
                }
                else if (attempt == 2 && !found && !onlyOnce)
                    await Apply(generation, () => { _art = null; _artHash = null; _artColour = null; _artPending = false; }).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            _log($"media: picture failed: {ex.Message}");
            await Apply(generation, () => _artPending = false).ConfigureAwait(false);
        }
    }

    /// Changes the art under the same gate as reading, then publishes.
    async Task Apply(int generation, Action change)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (generation != _generation || _disposed) return;
            change();
            if (_state != null) Publish(_state with { Art = _art, ArtColour = _artColour, ArtPending = _artPending });
        }
        finally { _gate.Release(); }
    }

    static async Task<byte[]?> ThumbnailAsync(IRandomAccessStreamReference? thumbnail)
    {
        if (thumbnail == null) return null;
        using var stream = await thumbnail.OpenReadAsync().AsTask().WaitAsync(CallLimit).ConfigureAwait(false);
        if (stream.Size == 0 || stream.Size > 12_000_000) return null;
        using var memory = new MemoryStream((int)stream.Size);
        using (var input = stream.AsStreamForRead())
            await input.CopyToAsync(memory).WaitAsync(CallLimit).ConfigureAwait(false);
        return memory.Length == 0 ? null : memory.ToArray();
    }

    /// 120 pixels on the shorter side, frozen so the UI thread can use it.
    static BitmapSource? Decode(byte[] bytes)
    {
        using var memory = new MemoryStream(bytes);
        var frame = BitmapDecoder.Create(memory, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        bool wide = frame.PixelWidth >= frame.PixelHeight;
        memory.Position = 0;
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        image.StreamSource = memory;
        if (wide) image.DecodePixelHeight = 120;
        else image.DecodePixelWidth = 120;
        image.EndInit();
        image.Freeze();
        return image;
    }

    // ---------- controls ----------

    async Task<bool> Send(Func<Session, Windows.Foundation.IAsyncOperation<bool>> command)
    {
        var session = _session;
        if (session == null) return false;
        try
        {
            bool ok = await command(session).AsTask().WaitAsync(CallLimit).ConfigureAwait(false);
            Schedule();
            return ok;
        }
        catch (Exception ex)
        {
            _log($"media: command failed: {ex.Message}");
            Schedule();
            return false;
        }
    }

    public Task<bool> TogglePlayPause() => Send(s => s.TryTogglePlayPauseAsync());
    public Task<bool> Next() => Send(s => s.TrySkipNextAsync());
    public Task<bool> Previous() => Send(s => s.TrySkipPreviousAsync());
    public Task<bool> SetShuffle(bool on) => Send(s => s.TryChangeShuffleActiveAsync(on));

    /// elapsed is counted from the start of the track; the player wants ticks including its StartTime.
    public Task<bool> Seek(TimeSpan elapsed) => Send(s => s.TryChangePlaybackPositionAsync((s.GetTimelineProperties().StartTime + elapsed).Ticks));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _debounce.Dispose();
        _heartbeat.Dispose();
        try
        {
            if (_manager != null)
            {
                _manager.SessionsChanged -= OnSessions;
                _manager.CurrentSessionChanged -= OnCurrent;
            }
        }
        catch (Exception ex) { _log($"media: {ex.Message}"); }
        Unwatch();
        _session = null;
    }
}
