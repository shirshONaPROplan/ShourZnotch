using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ShourZnotch.Core;

/// Startup order (DESIGN 4.7) and shutdown of the normal, running island.
sealed class ShourZnotchApp
{
    readonly Application _application;
    readonly string _data;

    SettingsStore _settings = null!;
    ActivityManager _manager = null!;
    IslandWindow _window = null!;
    IslandController _controller = null!;
    LevelWindow? _levels;
    InputController _input = null!;
    FeatureRegistry _features = null!;
    FeatureContext _context = null!;
    WindowWatcher _watcher = null!;
    MonitorTracker _screens = null!;
    ChromeFade _fade = null!;
    PerfMonitor _perf = null!;
    DispatcherTimer? _settle;
    TrayIcon _tray = null!;
    SettingsWindow? _settingsWindow;
    DispatcherTimer? _debug;
    IDisposable? _menuHold;
    nint _beforeMenu;
    bool _hotkeyFailed, _down;
    string? _loggedHotkey;

    readonly string _instance;

    public ShourZnotchApp(Application application, string dataDirectory, string instance = "main")
    {
        _application = application;
        _data = dataDirectory;
        _instance = instance;
    }

    public void Start()
    {
        var dispatcher = _application.Dispatcher;
        Directory.CreateDirectory(_data);
        _settings = new SettingsStore(_data, inMemory: false);
        var general = _settings.Get<GeneralSettings>(GeneralSettings.Section);

        // drawing with the processor saves the graphics driver's memory, and graphics memory stays free for D5 and Revit
        System.Windows.Media.RenderOptions.ProcessRenderMode = general.UseGraphicsChip
            ? System.Windows.Interop.RenderMode.Default : System.Windows.Interop.RenderMode.SoftwareOnly;
        _window = new IslandWindow();
        _window.Show();
        _window.SetScale(general.Scale);
        _manager = new ActivityManager(dispatcher);
        _controller = new IslandController(_window.Surface, _manager, _settings, dispatcher);
        var levels = _levels = new LevelWindow();
        _controller.Below = note => Log.Try("level bar", () => levels.Level(note));
        _window.Attach(_controller);
        ApplyMotion();

        var services = new ServiceHub();
        _watcher = new WindowWatcher { Rules = () => (general.HideFor, general.HideInAnyFullScreen) };
        _context = new FeatureContext
        {
            Activities = _manager,
            Island = _window,
            Foreground = _watcher,
            Settings = _settings,
            Services = services,
            Dispatcher = dispatcher,
            Log = Log.Write,
            Instance = _instance,
        };
        services.Add<IActivityManager>(_manager);
        services.Add<IIslandHost>(_window);
        _controller.Update();

        _features = new FeatureRegistry(_context, general);
        _features.PagesChanged += () => _controller.SetPages(_features.Pages);
        _features.Discover();
        _features.StartEnabled();

        _input = new InputController(_window, _controller, services);
        _window.SidewaysWheel += _input.SidewaysWheel;
        _input.MenuRequested += ShowMenu;

        _tray = new TrayIcon(general, () => _manager.AlertsPaused);
        _tray.OpenRequested += () => _controller.OpenPanel();
        _tray.PauseRequested += pause => _manager.PauseAlerts(pause ? TimeSpan.FromHours(1) : TimeSpan.Zero);
        _tray.LookRequested += look => { general.Look = look; _settings.Save(GeneralSettings.Section); };
        _tray.SettingsRequested += ShowSettings;
        _tray.HelpRequested += HelpWindow.ShowOnce;
        _tray.QuitRequested += () => _application.Shutdown();
        _tray.MenuClosed += () => dispatcher.BeginInvoke(AfterMenu);
        _controller.SettingsRequested += ShowSettings;

        _window.HotkeyPressed += _controller.TogglePanel;
        ApplyHotkey();
        _settings.Changed += OnSettingsChanged;
        SystemParameters.StaticPropertyChanged += OnSystemChanged;

        _screens = new MonitorTracker { Busy = () => _controller.IsOpen || _controller.Hovering };
        _watcher.Screen = () => _screens.Current;
        _screens.Moved += () =>
        {
            _window.MoveTo(_screens.Current);
            _watcher.Check();               // maximised and full screen are judged per screen
            _controller.SetMode(_watcher.Mode);
        };
        _screens.Start(general.FollowPointer);
        SystemEvents.DisplaySettingsChanged += OnScreens;
        _watcher.ModeChanged += () => _controller.SetMode(_watcher.Mode);
        _watcher.Changed += (_, _) => { _window.Raise(); _controller.OutsideActivity(); };
        _fade = new ChromeFade(_window);
        _watcher.OverChromeChanged += () => _fade.Watch(_watcher.OverChrome);
        _watcher.Start();
        _controller.SetMode(_watcher.Mode);

        _perf = new PerfMonitor
        {
            Watched = () => _settings.Get<ShourZnotch.Features.Studio.CrashGuardSettings>(ShourZnotch.Features.Studio.CrashGuardSettings.Section).Names(),
        };
        _perf.LightChanged += OnLightMode;
        _perf.Start();
        SystemEvents.SessionSwitch += OnSession;

        // hand back memory that is no longer used: after starting, then every 10 minutes, never mid-animation
        _settle = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(20) };
        _settle.Tick += (_, _) => Tidy();
        _settle.Start();

        if (WindowWatcher.Debugging) StartDebugLog();
        Log.Write("ShourZnotch started");
    }

    /// Revit or D5 opened (or memory is tight), or that is over again.
    void OnLightMode(bool light)
    {
        _watcher.Relax(light);
        Log.Write(light ? "Light mode on" : "Light mode off");
        // give back what can be given back
        if (light) _application.Dispatcher.InvokeAsync(Tidy, DispatcherPriority.ApplicationIdle);
    }

    void Tidy()
    {
        if (FrameClock.IsRunning || _settle == null) return;
        var wait = TidyWait(UserIdle.Time());
        _settle.Interval = wait ?? TimeSpan.FromMinutes(10);
        if (wait == null) Log.Try("tidy memory", TidyMemory);
    }

    /// A clean-up pauses every thread, the one that passes the volume keys on too, so it waits until nobody has
    /// typed for 5 seconds. Null: go ahead. Otherwise: how long until the next try.
    internal static TimeSpan? TidyWait(TimeSpan idle) => idle >= TimeSpan.FromSeconds(5) ? null : TimeSpan.FromSeconds(20);

    static void TidyMemory()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
    }

    void OnSession(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock)
            _application.Dispatcher.InvokeAsync(() => Decor.SetLocked(e.Reason == SessionSwitchReason.SessionLock));
    }

    public void OpenPanel()
    {
        _controller.OpenPanel();
    }

    void ApplyMotion()
    {
        var general = _settings.Get<GeneralSettings>(GeneralSettings.Section);
        _window.Surface.ReducedMotion = general.ReduceMotion || !SystemParameters.ClientAreaAnimation;
        FrameClock.Reduced = _window.Surface.ReducedMotion;
        _window.Surface.Glass = general.Glass;
        if (_levels != null) (_levels.Zoom, _levels.Still) = (general.Scale, _window.Surface.ReducedMotion);
        Springs.Open = general.OpenFaster ? Springs.Quick : Springs.Relaxed;
    }

    void ApplyHotkey()
    {
        bool wanted = _settings.Get<GeneralSettings>(GeneralSettings.Section).HotkeyEnabled;
        bool failed = !_window.SetHotkey(wanted) && wanted;
        if (failed && !_hotkeyFailed) Log.Write("Ctrl+Alt+Space and Ctrl+Alt+Shift+Space are both used by other programs");
        else if (wanted && !failed && _loggedHotkey != _window.HotkeyName)
            Log.Write($"Keyboard shortcut: {_loggedHotkey = _window.HotkeyName}");
        _hotkeyFailed = failed;
    }

    void OnSystemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.ClientAreaAnimation)) ApplyMotion();
    }

    void OnSettingsChanged(string section)
    {
        if (section != GeneralSettings.Section) return;
        var general = _settings.Get<GeneralSettings>(GeneralSettings.Section);
        ApplyMotion();
        ApplyHotkey();
        _window.SetScale(general.Scale);
        if (_screens.Following != general.FollowPointer) _screens.Start(general.FollowPointer);
        _watcher.Check();
        _controller.Update();
    }

    void OnScreens(object? sender, EventArgs e) => _application.Dispatcher.InvokeAsync(() => Log.Try("screens", () => { if (!_down) _screens.Refresh(); }));

    void ShowMenu()
    {
        _menuHold?.Dispose();
        _menuHold = _controller.HoldOpen();
        // without this the menu would not close when clicking somewhere else
        _beforeMenu = Native.GetForegroundWindow();
        Native.SetForegroundWindow(_window.Hwnd);
        _tray.ShowMenu();
    }

    void AfterMenu()
    {
        _menuHold?.Dispose();
        _menuHold = null;
        if (_beforeMenu != 0 && !_window.HasKeyboard && Native.GetForegroundWindow() == _window.Hwnd)
        {
            _watcher.ExpectReturn();     // handing focus back must not close what the menu just opened
            Native.SetForegroundWindow(_beforeMenu);
        }
        _beforeMenu = 0;
    }

    void ShowSettings()
    {
        if (_settingsWindow == null)
        {
            _settingsWindow = new SettingsWindow(_context, _features, () => _hotkeyFailed, () => _window.HotkeyName);
            _settingsWindow.Closed += (_, _) => { _settingsWindow = null; _settings.Flush(); };
            _settingsWindow.Show();
        }
        if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
        _settingsWindow.Activate();
    }

    /// SHOURZNOTCH_DEBUG=1: one line now and then, for checking that the island rests when nothing happens.
    void StartDebugLog()
    {
        _debug = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(5) };
        _debug.Tick += (_, _) => Log.Write($"state {_controller.State} mode {_watcher.Mode} frameClock {(FrameClock.IsRunning ? "running" : "stopped")}");
        _debug.Start();
    }

    public void Stop()
    {
        if (_down || _window == null) return;
        _down = true;
        _debug?.Stop();
        _settle?.Stop();
        SystemParameters.StaticPropertyChanged -= OnSystemChanged;
        Log.Try("stop features", () => _features?.StopAll());
        Log.Try("stop input", () => _input?.Dispose());
        _fade?.Dispose();
        SystemEvents.DisplaySettingsChanged -= OnScreens;
        SystemEvents.SessionSwitch -= OnSession;
        _perf?.Dispose();
        Log.Try("stop watcher", () => _watcher?.Dispose());
        Log.Try("stop screen tracker", () => _screens?.Dispose());
        Log.Try("save settings", () => _settings?.Flush());
        Log.Try("remove tray icon", () => _tray?.Dispose());
        Log.Try("close window", () => _window.Quit());
        Log.Write("ShourZnotch stopped");
    }
}
