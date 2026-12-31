using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using ShourZnotch.Core;
using Path = System.IO.Path;

namespace ShourZnotch.Features.Studio;

public enum SignalState { Running, Done, Error }

/// One data\signals\*.json file. Everything in it is shown as text only.
public sealed record Signal(string Title, string Text, double? Progress, SignalState State, string? Glyph);

/// Shows progress that your own scripts write into the data folder (DESIGN B3).
public sealed class SignalsFeature : IslandFeature
{
    public const int MaxBytes = 16 * 1024, MaxText = 80, MaxSignals = 5;
    static readonly TimeSpan Stale = TimeSpan.FromMinutes(30);

    FeatureContext? _ctx;
    FileSystemWatcher? _watcher;
    System.Threading.Timer? _soon, _sweep;
    string _folder = "";
    bool _due;
    readonly object _gate = new(), _scanning = new();
    readonly Dictionary<string, SignalActivity> _shown = new(StringComparer.OrdinalIgnoreCase);
    // only touched by the scan: what was last read from a running signal, and which finished ones were announced
    readonly Dictionary<string, Signal> _lastGood = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, DateTime> _announced = new(StringComparer.OrdinalIgnoreCase);

    public override string Id => "signals";
    public override string Name => "Script signals";
    public override string Description => "Shows progress that your own scripts report, for example an export.";
    public override int Order => 120;

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        lock (_scanning) { _lastGood.Clear(); _announced.Clear(); }
        _folder = Path.Combine(context.Settings.DataDirectory, "signals");
        _soon = new System.Threading.Timer(_ => Scan(), null, Timeout.Infinite, Timeout.Infinite);
        // also once a minute, for signals that have gone stale
        _sweep = new System.Threading.Timer(_ => Scan(), null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        try
        {
            Directory.CreateDirectory(_folder);
            _watcher = new FileSystemWatcher(_folder) { NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size, InternalBufferSize = 16 * 1024 };
            _watcher.Created += (_, _) => Soon(80);
            _watcher.Changed += (_, _) => Soon(80);
            _watcher.Renamed += (_, _) => Soon(80);
            _watcher.Deleted += (_, _) => Soon(80);
            _watcher.Error += (_, _) => Soon(500);
            _watcher.EnableRaisingEvents = true;
        }
        catch (Exception ex) { context.Log($"Script signals: {ex.Message}"); }
        Soon(0);
    }

    public override void Stop()
    {
        lock (_gate)
        {
            _watcher?.Dispose(); _watcher = null;
            _soon?.Dispose(); _soon = null;
            _due = false;
            _sweep?.Dispose(); _sweep = null;
            foreach (var activity in _shown.Values) _ctx?.Activities.Unregister(activity);
            _shown.Clear();
            _ctx = null;
        }
    }

    /// Asks for one scan shortly. A script that writes many times a second must not push it back for ever.
    void Soon(int milliseconds)
    {
        lock (_gate)
        {
            if (_due) return;
            _due = _soon?.Change(milliseconds, Timeout.Infinite) ?? false;
        }
    }

    /// Reads the folder off the UI thread, then applies the result on it. One scan at a time.
    void Scan()
    {
        lock (_scanning) ScanFolder();
    }

    void ScanFolder()
    {
        FeatureContext? context;
        lock (_gate) { context = _ctx; _due = false; }
        if (context == null) return;

        var running = new List<(string Name, Signal Signal, DateTime Written)>();
        var finished = new List<(string Name, Signal Signal)>();
        try
        {
            var now = DateTime.UtcNow;
            var files = new DirectoryInfo(_folder).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Take(50);
            foreach (var file in files)
            {
                if (file.Length > MaxBytes) continue;
                Signal? signal;
                var written = file.LastWriteTimeUtc;
                try
                {
                    using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var buffer = new byte[MaxBytes];
                    int length = stream.ReadAtLeast(buffer, buffer.Length, false);
                    signal = Parse(buffer.AsMemory(0, length));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    signal = null;
                    if (now - written < TimeSpan.FromSeconds(10)) Soon(300);
                }
                // half written or locked for a moment: keep showing what it said before, so it does not flicker
                if (signal == null && !_lastGood.TryGetValue(file.Name, out signal)) continue;

                bool old = now - written > Stale;
                if (signal.State == SignalState.Running)
                {
                    _lastGood[file.Name] = signal;
                    if (!old && running.Count < MaxSignals) running.Add((file.Name, signal, written));
                }
                else
                {
                    _lastGood.Remove(file.Name);
                    // if the file cannot be deleted it is found again every minute: announce it only once
                    if (!old && !(_announced.TryGetValue(file.Name, out var told) && told == written))
                    {
                        _announced[file.Name] = written;
                        finished.Add((file.Name, signal));
                    }
                    // our own data folder; a file written again in the meantime is left for the next scan
                    try
                    {
                        file.Refresh();
                        if (file.Exists && file.LastWriteTimeUtc == written) file.Delete();
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
        catch (DirectoryNotFoundException) { }
        catch (Exception ex) { context.Log($"Script signals: {ex.Message}"); }

        context.Ui(() => Apply(context, running, finished));
    }

    void Apply(FeatureContext context, List<(string Name, Signal Signal, DateTime Written)> running, List<(string Name, Signal Signal)> finished)
    {
        if (!ReferenceEquals(context, _ctx)) return;
        var keep = new HashSet<string>(running.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var name in _shown.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            context.Activities.Unregister(_shown[name]);
            _shown.Remove(name);
        }
        // oldest first, so the newest signal ends up in front
        foreach (var (name, signal, _) in running.OrderBy(r => r.Written))
        {
            if (_shown.TryGetValue(name, out var activity)) { activity.Show(signal); continue; }
            activity = new SignalActivity(name);
            activity.Show(signal);
            _shown[name] = activity;
            context.Activities.Register(activity);
            context.Log($"Signal running: {name}");
        }
        foreach (var (name, signal) in finished)
        {
            context.Activities.Post(FinishedAlert(name, signal));
            context.Log($"Signal {(signal.State == SignalState.Done ? "done" : "failed")}: {name}");
        }
    }

    /// Null if this is not a usable signal. Only text and a number are taken from it.
    public static Signal? Parse(ReadOnlyMemory<byte> json)
    {
        try
        {
            var bytes = json.Span;
            if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) json = json[3..];
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;

            string Read(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? Clean(v.GetString()) : "";

            var title = Read("title");
            if (title.Length == 0) return null;
            var state = Read("state").ToLowerInvariant() switch
            {
                "done" => SignalState.Done,
                "error" => SignalState.Error,
                "running" or "" => (SignalState?)SignalState.Running,
                _ => null,
            };
            if (state == null) return null;
            double? progress = root.TryGetProperty("progress", out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var d) && double.IsFinite(d)
                ? Math.Clamp(d, 0, 1) : null;
            // one symbol from the Windows icon font, nothing else
            var glyph = Read("glyph");
            return new Signal(title, Read("text"), progress, state.Value, glyph.Length == 1 && glyph[0] is >= '\uE000' and <= '\uF8FF' ? glyph : null);
        }
        catch (JsonException) { return null; }
    }

    static string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var line = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        if (line.Length <= MaxText) return line;
        int cut = char.IsHighSurrogate(line[MaxText - 1]) ? MaxText - 1 : MaxText;
        return line[..cut];
    }

    static IslandAlert FinishedAlert(string name, Signal signal)
    {
        bool failed = signal.State == SignalState.Error;
        return new IslandAlert
        {
            Key = "signal-" + name,
            Shape = AlertShape.Expanded,
            Size = new Size(371, 84),
            Duration = TimeSpan.FromSeconds(failed ? 8 : 5),
            Priority = 50,
            Tint = failed ? Theme.Red : Theme.Green,
            ShowKeyLine = failed,
            Expanded = () => StudioUi.IconRow(failed ? "\uE7BA" : "\uE73E", failed ? StudioUi.Red : StudioUi.Green, signal.Title,
                signal.Text.Length > 0 ? signal.Text : failed ? "Stopped with an error" : "Finished"),
        };
    }

    public override FrameworkElement CreateSettingsView(FeatureContext context)
    {
        var box = new TextBox
        {
            Text = "ShourZnotch.exe --signal export \"Exporting sheets\" --progress 0.4\r\nShourZnotch.exe --signal export \"Exporting sheets\" --done",
            IsReadOnly = true, FontFamily = new FontFamily("Consolas"), AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
        };
        return SettingsUi.Section("How to send a signal",
            box,
            new TextBlock
            {
                Text = "Run the first line while your script works and the second when it is finished. A script can also write a small file into the signals folder inside ShourZnotch's data folder. Signals are only shown as text, and one that stops changing for 30 minutes is dropped.",
                TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 8, 0, 0),
            });
    }

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        SignalActivity Make(double? progress)
        {
            var a = new SignalActivity("demo.json");
            a.Show(new Signal("Exporting sheets", "Sheet A-103 of 12", progress, SignalState.Running, null));
            return a;
        }
        yield return new DemoScene { Name = "signal-compact", State = IslandState.Compact, Attached = Make(0.4) };
        yield return new DemoScene { Name = "signal-compact-noprogress", State = IslandState.Compact, Attached = Make(null) };
        yield return new DemoScene { Name = "signal-expanded", State = IslandState.Expanded, Attached = Make(0.4), MorphFrom = IslandState.Compact };
        yield return new DemoScene { Name = "signal-expanded-noprogress", State = IslandState.Expanded, Attached = Make(null) };
        yield return new DemoScene { Name = "signal-done-alert", State = IslandState.AlertExpanded, Alert = FinishedAlert("demo", new Signal("Exporting sheets", "12 sheets saved", 1, SignalState.Done, null)), MorphFrom = IslandState.Idle };
        yield return new DemoScene { Name = "signal-error-alert", State = IslandState.AlertExpanded, Alert = FinishedAlert("demo", new Signal("Exporting sheets with a very long title that cannot possibly fit", "", null, SignalState.Error, null)) };
    }
}

sealed class SignalActivity : LiveActivity
{
    Signal _signal = new("", "", null, SignalState.Running, null);
    readonly List<Action> _views = new();

    public SignalActivity(string name) : base("signal-" + name, "Script", 50) => Tint = Theme.Blue;

    public override Size ExpandedSize => new(371, 84);

    public void Show(Signal signal)
    {
        _signal = signal;
        bool renamed = Title != signal.Title;
        Title = signal.Title;
        foreach (var update in _views) update();
        if (!IsActive) IsActive = true;
        else if (renamed) RaiseChanged();
    }

    void Bind(Action update) { _views.Add(update); update(); }

    string Glyph => _signal.Glyph ?? "\uE756";

    public override FrameworkElement CreateView(ViewSlot slot)
    {
        switch (slot)
        {
            case ViewSlot.Leading or ViewSlot.Minimal:
            {
                var icon = Theme.Icon("", 16, StudioUi.Blue);
                Bind(() => icon.Text = Glyph);
                return icon;
            }
            case ViewSlot.Trailing:
            {
                var text = Theme.Number("", 14, FontWeights.SemiBold, StudioUi.Blue);
                Bind(() =>
                {
                    text.Text = _signal.Progress is { } p ? StudioUi.Percent(Math.Floor(p * 100)) : "\uE9D9";
                    text.FontFamily = _signal.Progress != null ? Theme.Body : Theme.Icons;
                });
                return text;
            }
            default:
                return Expanded();
        }
    }

    FrameworkElement Expanded()
    {
        var root = new Grid { Margin = new Thickness(24, 0, 24, 0) };
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        root.ColumnDefinitions.Add(new ColumnDefinition());

        var icon = Theme.Icon("", 26, StudioUi.Blue);
        icon.Margin = new Thickness(0, 0, 16, 0);
        root.Children.Add(icon.In(0));

        var column = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var line = new DockPanel();
        var percent = Theme.Number("", 13, FontWeights.SemiBold, StudioUi.Blue);
        percent.Margin = new Thickness(8, 0, 0, 0);
        DockPanel.SetDock(percent, Dock.Right);
        line.Children.Add(percent);
        var title = Theme.Text("", 15, FontWeights.SemiBold);
        line.Children.Add(title);
        column.Children.Add(line);
        var text = StudioUi.Secondary("", 12);
        column.Children.Add(text);
        const double width = 371 - 48 - 26 - 16;
        var bar = StudioUi.Bar(width, 4, 0, StudioUi.Blue);
        bar.HorizontalAlignment = HorizontalAlignment.Left;
        bar.Margin = new Thickness(0, 6, 0, 0);
        column.Children.Add(bar);
        Grid.SetColumn(column, 1);
        root.Children.Add(column.In(0));

        Bind(() =>
        {
            icon.Text = Glyph;
            title.Text = _signal.Title;
            text.Text = _signal.Text;
            text.Visibility = _signal.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            percent.Text = _signal.Progress is { } p ? StudioUi.Percent(Math.Floor(p * 100)) : "";
            bar.Visibility = _signal.Progress != null ? Visibility.Visible : Visibility.Collapsed;
            StudioUi.SetBar(bar, _signal.Progress ?? 0, StudioUi.Blue);
        });
        return root;
    }
}
