using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace ShourZnotch.Core;

/// Ordinary window: General, one page per feature, About. It follows the Windows light or dark theme
/// (set on this window only; on the application it would restyle the island).
sealed class SettingsWindow : Window
{
    readonly FeatureContext _context;
    readonly FeatureRegistry _features;
    readonly Func<bool> _hotkeyFailed;
    readonly ListBox _list = new() { Width = 190, BorderThickness = new Thickness(0), Margin = new Thickness(8) };
    readonly ScrollViewer _page = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Padding = new Thickness(24, 20, 24, 20) };
    readonly Func<string> _hotkeyName;

    public SettingsWindow(FeatureContext context, FeatureRegistry features, Func<bool> hotkeyFailed, Func<string> hotkeyName)
    {
        _context = context;
        _features = features;
        _hotkeyFailed = hotkeyFailed;
        _hotkeyName = hotkeyName;
        Title = "ShourZnotch settings";
        Width = 720; Height = 560;
        MinWidth = 560; MinHeight = 400;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Log.Try("settings theme", () => ThemeMode = ThemeMode.System);

        var root = new DockPanel();
        DockPanel.SetDock(_list, Dock.Left);
        root.Children.Add(_list);
        root.Children.Add(_page);
        Content = root;

        Add("General", GeneralPage);
        foreach (var entry in features.Entries) Add(entry.Feature.Name, () => FeaturePage(entry));
        Add("About", AboutPage);
        _list.SelectionChanged += (_, _) => Log.Try("settings page", ShowPage);
        _list.SelectedIndex = 0;
    }

    void Add(string title, Func<UIElement> create) => _list.Items.Add(new ListBoxItem { Content = title, Tag = create });

    void ShowPage()
    {
        if (_list.SelectedItem is ListBoxItem { Tag: Func<UIElement> create })
        {
            _page.Content = create();
            _page.ScrollToTop();
        }
    }

    static TextBlock Heading(string text) =>
        new() { Text = text, FontSize = 20, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) };

    static TextBlock Note(string text) =>
        new() { Text = text, TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 0, 0, 12) };

    UIElement GeneralPage()
    {
        var g = _context.Settings.Get<GeneralSettings>(GeneralSettings.Section);
        void Save() => _context.Settings.Save(GeneralSettings.Section);
        var panel = new StackPanel();
        panel.Children.Add(Heading("General"));

        panel.Children.Add(SettingsUi.Section("Appearance",
            SettingsUi.Choice("Look", new[] { "Pill", "Notch" }, (int)g.Look, i => { g.Look = (IslandLook)i; Save(); }),
            SettingsUi.Choice("Colour", new[] { "Black", "Glass" }, g.Glass ? 1 : 0, i => { g.Glass = i == 1; Save(); }),
            SettingsUi.Slider("Size", 0.8, 1.3, 0.05, g.Scale, v => $"{v * 100:0}%", v => { g.Scale = Math.Round(v, 2); Save(); }),
            SettingsUi.Toggle("Reduce motion", g.ReduceMotion, v => { g.ReduceMotion = v; Save(); },
                "Fade instead of moving. Also applies when Windows animations are switched off."),
            SettingsUi.Toggle("Open faster", g.OpenFaster, v => { g.OpenFaster = v; Save(); },
                "Off brings back the slower, softer opening."),
            SettingsUi.Toggle("Draw with the graphics chip", g.UseGraphicsChip, v => { g.UseGraphicsChip = v; Save(); },
                "Off saves memory. Turn on only if the animation stutters; restart ShourZnotch afterwards.")));

        var over = new[] { GeneralSettings.OverAuto, GeneralSettings.OverLine, GeneralSettings.OverStay };
        var keyboard = SettingsUi.Toggle($"Open with {_hotkeyName()}", g.HotkeyEnabled, v => { g.HotkeyEnabled = v; Save(); ShowPage(); },
            g.HotkeyEnabled && _hotkeyFailed() ? "Another program already uses this shortcut." : null);

        panel.Children.Add(SettingsUi.Section("Behaviour",
            SettingsUi.Choice("Screen", new[] { "Follow the pointer", "Main screen only" }, g.FollowPointer ? 0 : 1,
                i => { g.FollowPointer = i == 0; Save(); }),
            SettingsUi.Choice("When you click the island", new[] { "Opens the app", "Expands" }, g.ClickOpensApp ? 0 : 1,
                i => { g.ClickOpensApp = i == 0; Save(); }),
            SettingsUi.Toggle("Expand when the pointer rests on it", g.HoverExpands, v => { g.HoverExpands = v; Save(); }),
            SettingsUi.Choice("Over a maximised window",
                new[] { "Thin line, or pill when busy", "Always a thin line", "Same as the desktop" },
                Math.Max(0, Array.IndexOf(over, g.OverMaximised)), i => { if (i >= 0) { g.OverMaximised = over[i]; Save(); } },
                "Busy means music, a timer or another live activity."),
            SettingsUi.Toggle("Show alerts over maximised windows", g.AlertsOverMaximised, v => { g.AlertsOverMaximised = v; Save(); }),
            keyboard,
            SettingsUi.Toggle("Start with Windows", Autostart.IsEnabled, Autostart.Set)));

        var programs = new TextBox { Text = string.Join(", ", g.HideFor), Width = 220 };
        System.Windows.Automation.AutomationProperties.SetName(programs, "Hide completely for these programs");
        void Keep()
        {
            var next = HideRules.Parse(programs.Text);
            if (!next.SequenceEqual(g.HideFor)) { g.HideFor = next; Save(); }
            programs.Text = string.Join(", ", g.HideFor);
        }
        programs.LostFocus += (_, _) => Keep();
        programs.KeyDown += (_, e) => { if (e.Key == System.Windows.Input.Key.Enter) Keep(); };
        panel.Children.Add(SettingsUi.Section("Games and full screen",
            SettingsUi.Row("Hide completely for these programs", programs,
                "Names as Task Manager shows them on its Details tab, separated by commas. For a presentation, add POWERPNT."),
            SettingsUi.Toggle("Hide over every full-screen program", g.HideInAnyFullScreen, v => { g.HideInAnyFullScreen = v; Save(); })));
        panel.Children.Add(Note("Some games cover everything in full screen. Set them to borderless to see the island."));
        panel.Children.Add(UsageLine());
        return panel;
    }

    /// What ShourZnotch itself is using, refreshed every 2 s while this page is showing.
    static TextBlock UsageLine()
    {
        var line = Note("Measuring...");
        var me = System.Diagnostics.Process.GetCurrentProcess();
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var last = Usage.Of(me);
        var at = clock.Elapsed;
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += (_, _) =>
        {
            var now = Usage.Of(me);
            var t = clock.Elapsed;
            line.Text = $"ShourZnotch is using {Usage.Percent(now.Processor - last.Processor, t - at):0.0}% of the processor and "
                      + $"{now.PrivateWorkingSetMb:0} MB of memory ({now.CommittedMb:0} MB committed)."
                      + (Decor.Light ? " Light mode is on." : "");
            last = now; at = t;
        };
        line.Loaded += (_, _) => timer.Start();
        line.Unloaded += (_, _) => timer.Stop();
        return line;
    }

    UIElement FeaturePage(FeatureRegistry.Entry entry)
    {
        var feature = entry.Feature;
        var panel = new StackPanel();
        panel.Children.Add(Heading(feature.Name));
        panel.Children.Add(Note(feature.Description));
        panel.Children.Add(SettingsUi.Toggle("On", _features.IsEnabled(feature), v =>
        {
            _features.SetEnabled(entry, v);
            ShowPage();
        }));
        if (entry.Failed) panel.Children.Add(Note("Could not start. The log in the data folder says why."));

        FrameworkElement? extra = null;
        bool ok = Log.Try($"settings of {feature.Id}", () => extra = feature.CreateSettingsView(_context));
        if (!ok) panel.Children.Add(Note("The settings for this feature could not be shown."));
        if (extra != null)
        {
            extra.Margin = new Thickness(0, 12, 0, 0);
            panel.Children.Add(extra);
        }
        return panel;
    }

    UIElement AboutPage()
    {
        var panel = new StackPanel();
        panel.Children.Add(Heading("About"));
        var version = typeof(SettingsWindow).Assembly.GetName().Version;
        panel.Children.Add(Note($"ShourZnotch {version?.ToString(3)}"));
        var open = new Button { Content = "Open data folder", HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 16), Padding = new Thickness(12, 4, 12, 4) };
        open.Click += (_, _) => Log.Try("open data folder", () =>
        {
            Directory.CreateDirectory(_context.Settings.DataDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_context.Settings.DataDirectory}\""));
        });
        panel.Children.Add(open);
        panel.Children.Add(Note("App notifications are not included yet: Windows needs a signed installer for that."));
        return panel;
    }
}
