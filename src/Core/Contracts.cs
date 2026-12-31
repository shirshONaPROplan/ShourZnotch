using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace ShourZnotch.Core;

public enum IslandLook { Pill, Notch }

public enum IslandState { Hidden, Line, Idle, Compact, AlertWide, AlertExpanded, Expanded, Panel }

public enum ViewSlot { Leading, Trailing, Minimal, Expanded }

public enum AlertShape { Wide, Expanded }

/// A small symbol beside the time, or in the empty middle of a busy island: it says something is on without taking
/// the island over. Text is a letter, or one character from Segoe Fluent Icons. With Clicked it takes a click.
public sealed record IslandMark(string Text, Color Color, Action? Clicked = null, int Rank = 5, bool FadesOverChrome = false);

/// What the capsule beside the island says. With Text it is a short note (a device's name); without, it is a level
/// from 0 to 1, red when muted and blue when full. Glyph is one character from Segoe Fluent Icons.
/// Push: +1 the level was pushed up, -1 down, 0 neither.
public sealed record SideNote(string Glyph, string? Text = null, double Level = 0, bool Muted = false, int Push = 0);

/// Rectangle of a shared element, in DIPs, relative to the TOP-LEFT of the island body in that state.
public readonly record struct ElementPose(double X, double Y, double Width, double Height, double Radius = 0, double Opacity = 1);

/// One live visual that exists in several states and MOVES between them (never crossfaded).
public sealed class SharedElement
{
    public required string Key { get; init; }
    /// The host gives this element a fixed layout size of NaturalSize and only ever changes its RenderTransform, Clip and Opacity.
    public required FrameworkElement Element { get; init; }
    public required Size NaturalSize { get; init; }
    /// Returns the pose for a state given the body size of that state; null = not shown there (fades out where it is).
    public required Func<IslandState, IslandLook, Size, ElementPose?> PoseFor { get; init; }
    /// True: host clips the element to a rounded rect of ElementPose.Radius.
    public bool ClipToRadius { get; init; }
}

/// Attached property: inside an Expanded view, groups 0,1,2.. enter one after another (30 ms apart).
/// Set only on direct children of the view's root Panel. Children without it count as group 0.
public static class Stagger
{
    public static readonly DependencyProperty GroupProperty = DependencyProperty.RegisterAttached("Group", typeof(int), typeof(Stagger), new PropertyMetadata(0));
    public static T In<T>(this T element, int group) where T : FrameworkElement { element.SetValue(GroupProperty, group); return element; }
    public static int GetGroup(DependencyObject element) => (int)element.GetValue(GroupProperty);
}
/// Which small circle an activity takes when it is not in the middle.
/// Outer: a circle of its own, left of the left one; it never competes for the other two.
/// None: nowhere on the island until it is opened on purpose (its mark says it is there).
public enum CircleSide { Either, Left, Right, Outer, None }

public abstract class LiveActivity
{
    bool _isActive;

    protected LiveActivity(string id, string title, int priority)
    {
        Id = id; Title = title; Priority = priority;
    }

    public string Id { get; }
    /// Used for accessibility and the right-click menu.
    public string Title { get; protected set; }
    /// See the priority table in DESIGN.md. Higher wins.
    public int Priority { get; protected set; }
    /// False = registered but not shown (e.g. nothing playing, or owning app is in front).
    public bool IsActive
    {
        get => _isActive;
        protected set { if (_isActive != value) { _isActive = value; RaiseChanged(); } }
    }
    public Color Tint { get; protected set; } = Colors.White;
    /// Draw a 1 DIP outline in Tint around the island while this activity is attached.
    public virtual bool ShowKeyLine => false;
    /// A soft light in Tint round the island while this activity is attached.
    public virtual bool Glows => false;
    public virtual CircleSide Side => CircleSide.Either;
    /// Wider than the circle: the circle on the right stretches into a slim pill this wide. 0: a circle.
    public virtual double CircleWidth => 0;
    /// True: it only ever sits in a circle, never in the middle, and does not count as something going on
    /// (it does not keep the pill over maximised windows).
    public virtual bool CircleOnly => false;
    /// True: whatever else is running, it keeps its circle (a question waiting for you).
    public virtual bool Insists => false;
    /// True: its compact pill keeps the time, on the left of the middle, and pressing the time opens the panel.
    public virtual bool ShowsTime => false;
    /// True: it does not, on its own, keep the pill over maximised windows (a gentle reminder, not something going on).
    public virtual bool Unobtrusive => false;
    public virtual Size CompactSize => new(Metrics.CompactWidth, Metrics.CompactHeight);
    /// Width 371-408; height 84-160 (Now Playing alone uses 204). Call RaiseChanged() after changing it.
    public virtual Size ExpandedSize => new(371, 160);

    /// Called on the UI thread, at most once per slot per activity; the host caches the result.
    /// The view must look right immediately after construction (snapshots never raise Loaded).
    /// Start timers in Loaded and stop them in Unloaded: the host removes views that are not visible.
    public abstract FrameworkElement CreateView(ViewSlot slot);
    public virtual IReadOnlyList<SharedElement> SharedElements => Array.Empty<SharedElement>();

    /// Click on compact/minimal or on empty space of expanded. False = nothing to open; the host expands instead.
    public virtual bool Open() => false;
    /// With "clicking expands" set: whether a click here on the opened card (DIPs from its top left) opens the app.
    public virtual bool OpensAt(Point card) => true;
    /// delta in wheel units (120 = one notch). Return true if handled.
    public virtual bool OnWheel(int delta, bool horizontal, IslandState state) => false;

    public event EventHandler? Changed;
    /// UI thread only. Tells the manager that activity state, priority, tint, or size changed (not needed for content).
    protected void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    public event EventHandler? PeekRequested;
    /// UI thread. Over a maximised window: show Compact for 2.5 s, then return to the thin line. Ignored elsewhere.
    protected void RequestPeek() => PeekRequested?.Invoke(this, EventArgs.Empty);
}

/// Short message. Keep ONE instance per kind (e.g. volume), mutate your own view models, and Post it again:
/// posting the instance that is already on screen only restarts its timer.
public sealed class IslandAlert
{
    /// A queued or visible alert with the same Key is replaced instead of queued behind.
    public required string Key { get; init; }
    public AlertShape Shape { get; init; } = AlertShape.Wide;
    /// Null = AlertWide 300 x 36.67, or AlertExpanded 371 x 84.
    public Size? Size { get; init; }
    public TimeSpan Duration { get; init; } = TimeSpan.FromSeconds(2.5);
    /// 0 info, 50 important, 100 critical (critical stays queued through full screen).
    public int Priority { get; init; }
    public Color Tint { get; init; } = Colors.White;
    public bool ShowKeyLine { get; init; }
    /// Expanded only: the small circles stay beside it. Keep it no wider than 340, or the volume level has no room.
    public bool KeepCircles { get; init; }
    /// Good news: the island bounces and throws a few coloured dots as it arrives.
    public bool Celebrate { get; init; }
    /// Wide uses Leading + Trailing. Expanded uses Expanded.
    public Func<FrameworkElement>? Leading { get; init; }
    public Func<FrameworkElement>? Trailing { get; init; }
    public Func<FrameworkElement>? Expanded { get; init; }
    public Action? Clicked { get; init; }
    public Action? Dismissed { get; init; }
}

public sealed class PanelPage
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    /// One character from Segoe Fluent Icons.
    public required string Glyph { get; init; }
    public required int Order { get; init; }
    /// Page body, laid out at 528 x (Height - 60). Created lazily, cached.
    public required Func<FrameworkElement> Create { get; init; }
    /// Total panel height including the 60 DIP header: 200 to 400.
    public double Height { get; init; } = 320;
    /// Host activates the window when this page is shown so text boxes can take typing.
    public bool NeedsKeyboard { get; init; }
}

public interface IActivityManager
{
    /// All members may be called from any thread; calls are marshalled to the UI thread.
    void Register(LiveActivity activity);
    void Unregister(LiveActivity activity);
    void Post(IslandAlert alert);
    void Dismiss(string alertKey);
    /// Active activities, best first. Read on the UI thread.
    IReadOnlyList<LiveActivity> Active { get; }
    IslandAlert? CurrentAlert { get; }
    /// The user has paused alerts.
    bool AlertsPaused { get; }
    /// Makes this activity the attached one until it ends (user tapped its circle).
    void Promote(LiveActivity activity);
    event EventHandler? Changed;
}

public interface IIslandHost
{
    nint Hwnd { get; }
    IslandState State { get; }
    event EventHandler? StateChanged;
    void Expand();
    void Collapse();
    /// Null = last used page.
    void OpenPanel(string? pageId = null);
    /// Activates the island window so a TextBox can be focused. The previous foreground window is remembered.
    void RequestKeyboard();
    /// Returns focus to the previous window. Host also calls it on Esc and when the panel closes.
    void ReleaseKeyboard();
    /// While any returned token is undisposed the island does not auto-collapse (drag in progress, slider captured, menu open).
    IDisposable HoldOpen();
    /// Hook receives (msg, wParam, lParam) for the island HWND on the UI thread. Dispose to remove.
    IDisposable AddMessageHook(Action<int, nint, nint> hook);
    /// Small privacy-style dot inside the island (microphone green, camera blue, location gold). Null colour removes it. Any thread.
    void SetIndicator(string key, Color? color);
    /// Two show at once: one that takes a click first, then symbols, then letters. Null removes it. Any thread.
    void SetMark(string key, IslandMark? mark);
    /// A capsule beside the island for a moment, covering nothing. Null puts it away. Any thread.
    void ShowBeside(SideNote? note);
    /// Opens this activity's card, as a press on its circle does. UI thread.
    void Open(LiveActivity activity);
}

public interface IForegroundWatcher
{
    /// Process name without ".exe" of the foreground window, "" if unknown. UI thread.
    string ProcessName { get; }
    nint Hwnd { get; }
    /// Raised on the UI thread, after the foreground window has been stable for 120 ms.
    event EventHandler? Changed;
}

public interface ISettingsStore
{
    /// Returns the single live instance of a section (created with defaults if missing). UI thread.
    T Get<T>(string section) where T : class, new();
    /// Call after mutating a section. Writes to disk after 500 ms and raises Changed(section).
    void Save(string section);
    event Action<string>? Changed;
    /// Absolute path of the data folder.
    string DataDirectory { get; }
}

/// Lets features find each other without referencing each other's classes. Get may return null: always handle it.
public interface IServiceHub
{
    void Add<T>(T service) where T : class;
    void Remove<T>(T service) where T : class;
    T? Get<T>() where T : class;
}

public sealed class FeatureContext
{
    public required IActivityManager Activities { get; init; }
    public required IIslandHost Island { get; init; }
    public required IForegroundWatcher Foreground { get; init; }
    public required ISettingsStore Settings { get; init; }
    public required IServiceHub Services { get; init; }
    public required Dispatcher Dispatcher { get; init; }
    /// "main" unless started with --instance (tests); used to name pipes.
    public string Instance { get; init; } = "main";
    /// Appends one line to data\shourznotch.log (thread safe, 1 MB cap).
    public required Action<string> Log { get; init; }
    /// Fire and forget onto the UI thread; exceptions are logged.
    public void Ui(Action action) => Dispatcher.InvokeAsync(() => { try { action(); } catch (Exception ex) { Log(ex.ToString()); } });
}

/// Sample content for --snapshot and --demo. Built from sample models only: no OS calls, no services, no context.
public sealed class DemoScene
{
    /// File-name safe, e.g. "music-expanded".
    public required string Name { get; init; }
    public required IslandState State { get; init; }
    public LiveActivity? Attached { get; init; }
    public LiveActivity? Right { get; init; }
    public LiveActivity? Left { get; init; }
    public LiveActivity? Outer { get; init; }
    public IslandAlert? Alert { get; init; }
    public PanelPage? Page { get; init; }
    public Color? Indicator { get; init; }
    public IReadOnlyDictionary<string, IslandMark>? Marks { get; init; }
    public SideNote? Beside { get; init; }
    /// If set, --snapshot also renders the morph MorphFrom -> State at 0, 25, 50, 75 and 100 percent.
    public IslandState? MorphFrom { get; init; }
}

/// One user-visible feature. Discovered by reflection: any non-abstract subclass with a public parameterless constructor.
/// The constructor must do nothing observable (no OS calls).
public abstract class IslandFeature
{
    public abstract string Id { get; }
    public abstract string Name { get; }
    /// One plain sentence shown under the switch in Settings.
    public abstract string Description { get; }
    public abstract int Order { get; }
    public virtual bool EnabledByDefault => true;
    /// UI thread. Must return quickly; do slow work in Task.Run.
    public abstract void Start(FeatureContext context);
    /// UI thread. Unregister everything; Start may be called again later.
    public abstract void Stop();
    /// Called after Start.
    public virtual IEnumerable<PanelPage> GetPages() => Array.Empty<PanelPage>();
    /// Extra controls under the feature's switch in Settings; null = none. Called whether or not the feature runs.
    public virtual FrameworkElement? CreateSettingsView(FeatureContext context) => null;
    /// Called on an instance that was never started.
    public virtual IEnumerable<DemoScene> GetDemoScenes() => Array.Empty<DemoScene>();
}

// ---------- cross-feature services ----------

/// Things that finish without a word, told to whoever sums them up for someone who was away. UI thread.
public interface IAwayNews
{
    void Add(string kind, string which);
}

public interface IShelfService
{
    int Count { get; }
    void Add(IEnumerable<string> paths);
}

public sealed record AudioOutput(string Id, string Name, bool IsDefault);

public interface IAudioControl
{
    /// 0..1, default output device.
    double Volume { get; set; }
    bool Muted { get; set; }
    /// Raised on the UI thread for any change, including our own.
    event EventHandler? Changed;
    IReadOnlyList<AudioOutput> GetOutputs();
    bool SetDefaultOutput(string id);
}

public interface IBrightnessControl
{
    bool IsAvailable { get; }
    /// 0..1, built-in display.
    double Brightness { get; set; }
    event EventHandler? Changed;
}
