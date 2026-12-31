using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Tools;

public sealed class NotesFeature : IslandFeature
{
    NotesStore? _store;         // kept after Stop: a page built earlier keeps writing to the same place

    public override string Id => "notes";
    public override string Name => "Notes";
    public override string Description => "One plain page to jot things down. It saves itself.";
    public override int Order => 50;
    public override bool EnabledByDefault => false;      // off until switched on in Settings

    public override void Start(FeatureContext context) =>
        _store ??= new NotesStore(Path.Combine(context.Settings.DataDirectory, "notes.txt"), context.Log);

    public override void Stop() => _store?.Flush();

    public override IEnumerable<PanelPage> GetPages()
    {
        yield return Page(() => new NotesPage(_store!));
    }

    static PanelPage Page(Func<FrameworkElement> create) => new()
    {
        Id = "notes", Title = "Notes", Glyph = "\uE70B", Order = 50, Height = 320, Create = create, NeedsKeyboard = true,
    };

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        yield return new DemoScene
        {
            Name = "notes-page", State = IslandState.Panel,
            Page = Page(() =>
            {
                var store = new NotesStore(null);
                store.Text = "Release on Friday\n- write the notes\n- test on a second screen\n- take two pictures\n\nAsk about the colour of the icon.";
                return new NotesPage(store);
            }),
        };
        yield return new DemoScene { Name = "notes-empty", State = IslandState.Panel, Page = Page(() => new NotesPage(new NotesStore(null))) };
    }
}

/// data\notes.txt. Saved 800 ms after typing stops, when the page goes away and on exit.
sealed class NotesStore
{
    readonly string? _file;
    readonly Action<string> _log;
    DispatcherTimer? _timer;
    string _text = "";
    bool _dirty;

    public NotesStore(string? file, Action<string>? log = null)
    {
        _file = file;
        _log = log ?? (_ => { });
        Load();
    }

    /// False when the file exists but could not be read: saving then would wipe what is in it.
    public bool Readable { get; private set; } = true;
    public event Action? Saved;

    public string Text
    {
        get => _text;
        set
        {
            if (_text == value || !Readable) return;
            _text = value;
            _dirty = true;
            if (_file == null) return;
            if (_timer == null)
            {
                _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(800) };
                _timer.Tick += (_, _) => Flush();
            }
            _timer.Stop();
            _timer.Start();
        }
    }

    public void Load()
    {
        if (_file == null || _dirty) return;
        try
        {
            _text = File.Exists(_file) ? File.ReadAllText(_file, Encoding.UTF8) : "";
            Readable = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Readable = false;
            _log($"Notes could not be read: {ex.Message}");
        }
    }

    public void Flush()
    {
        _timer?.Stop();
        if (!_dirty || _file == null) return;
        try
        {
            SafeFile.WriteText(_file, _text);
            _dirty = false;
            Saved?.Invoke();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"Notes not saved: {ex.Message}");
            _timer?.Start();        // try again shortly
        }
    }
}

sealed class NotesPage : Grid
{
    public NotesPage(NotesStore store)
    {
        Margin = new Thickness(8, 0, 8, 14);
        var (view, box) = ToolsUi.Input("Type anything. It saves itself.", multiline: true);
        box.MaxLength = 200_000;
        Children.Add(view);

        void Show()
        {
            box.IsReadOnly = !store.Readable;
            var text = store.Readable ? store.Text : "notes.txt could not be opened, so it is left alone. Close other programs that use it.";
            if (box.Text == text) return;
            box.Text = text;
            box.CaretIndex = text.Length;
        }
        Show();
        box.TextChanged += (_, _) => { if (!box.IsReadOnly) store.Text = box.Text; };
        ToolsUi.WhileShown(this, () => { store.Load(); Show(); }, store.Flush);
    }
}
