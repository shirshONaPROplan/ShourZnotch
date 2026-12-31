using System.Windows.Media;
using ShourZnotch.Core;

namespace ShourZnotch.Features.NowPlaying;

/// What the views can ask for. Null in sample scenes, which only look.
interface IPlayerCommands
{
    void TogglePlay();
    void Next();
    void Previous();
    void ToggleShuffle();
    void Seek(TimeSpan position);
    bool Open();
    /// Empty when outputs cannot be listed.
    IReadOnlyList<AudioOutput> Outputs();
    void SelectOutput(string id);
    void OpenSoundSettings();
    /// Changes the volume by 2% per notch and returns the new value, or null if it cannot.
    double? NudgeVolume(int notches);
}

/// Everything the Now Playing views show. Changed by the feature, on the UI thread only.
sealed class NowPlayingModel
{
    public string Title = "", Artist = "";
    public ImageSource? Art;
    public bool Playing, Shuffle;
    public bool Seekable = true, CanToggle = true, CanNext = true, CanPrevious = true, CanShuffle = true;
    public TimeSpan Duration;
    public Color BarColour = Theme.SpotifyGreen;
    public string OutputName = "";
    /// Goes up by one for every new track; the views animate when it changes.
    public int Track;

    // position: where it was at AnchorUtc, moving on while playing
    public TimeSpan Anchor;
    public DateTime AnchorUtc;
    public double Rate = 1;
    /// Sample scenes stand still.
    public bool Frozen;

    TimeSpan? _seek;
    DateTime _seekMade, _seekUntil;

    public event Action? Changed;
    public void Notify() => Changed?.Invoke();

    TimeSpan Reported(DateTime now)
    {
        var at = Anchor;
        if (Playing && !Frozen) at += (now - AnchorUtc) * Rate;
        return Clamp(at);
    }

    TimeSpan Clamp(TimeSpan at) =>
        at < TimeSpan.Zero ? TimeSpan.Zero : Duration > TimeSpan.Zero && at > Duration ? Duration : at;

    /// The elapsed time to show. After a seek the requested place is shown until the player confirms it, at most 1.2 s.
    public TimeSpan Position
    {
        get
        {
            var now = DateTime.UtcNow;
            var reported = Reported(now);
            if (_seek is not { } target) return reported;
            var expected = Clamp(Playing ? target + (now - _seekMade) * Rate : target);
            if (now >= _seekUntil || (reported - expected).Duration() < TimeSpan.FromSeconds(1.5)) { _seek = null; return reported; }
            return expected;
        }
    }

    public void ShowSeek(TimeSpan target)
    {
        _seekMade = DateTime.UtcNow;
        _seekUntil = _seekMade + TimeSpan.FromSeconds(1.2);
        _seek = Clamp(target);
    }

    public void ForgetSeek() => _seek = null;

    public static string Time(TimeSpan t) => t.TotalHours >= 1
        ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}"
        : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}
