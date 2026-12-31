using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using ShourZnotch.Core;

namespace ShourZnotch.Features.Studio;

/// Says when pyRevit's agent is waiting in Revit for Keep or Discard. It only takes you there; it never answers.
public sealed class RevitAskFeature : IslandFeature
{
    const string Key = "revit-ask", Title = "pyRevit Agent";

    FeatureContext? _ctx;
    DispatcherTimer? _look;
    EventHandler? _foreground;
    nint _dialog;
    bool _shown;

    // test seams: the dialog that is open (given the one already known), and going to it
    internal Func<nint, nint> Find = FindDialog;
    internal Func<nint, bool> Go = GoTo;

    public override string Id => Key;
    public override string Name => "Revit approvals";
    public override string Description => "A key beside the time while Claude's changes in Revit wait for your Keep or Discard. Click it to go there.";
    public override int Order => 135;

    public override void Start(FeatureContext context)
    {
        _ctx = context;
        _dialog = 0;
        _shown = false;
        // a look once a second: the dialog opens without coming to the front while you are in another program
        _look = new DispatcherTimer(DispatcherPriority.Normal, context.Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _look.Tick += (_, _) => Log.Try("revit approval", Check);
        _look.Start();
        _foreground = (_, _) => Log.Try("revit approval", Check);
        context.Foreground.Changed += _foreground;
    }

    public override void Stop()
    {
        _look?.Stop(); _look = null;
        if (_ctx != null && _foreground != null) _ctx.Foreground.Changed -= _foreground;
        _foreground = null;
        if (_shown) _ctx?.Island.SetMark(Key, null);
        _shown = false;
        _ctx = null;
    }

    internal void Check()
    {
        if (_ctx == null) return;
        nint found = Find(_dialog);
        if (found != _dialog) _ctx.Log(found != 0 ? "Revit approval: waiting" : "Revit approval: closed");
        _dialog = found;
        // in Revit the dialog is in front of you already
        bool away = found != 0 && !string.Equals(_ctx.Foreground.ProcessName, "Revit", StringComparison.OrdinalIgnoreCase);
        if (away == _shown) return;
        _shown = away;
        _ctx.Island.SetMark(Key, away ? Mark(() => Go(_dialog)) : null);
    }

    static IslandMark Mark(Func<bool> go) => new("\uE8D7", Theme.Blue, () => go(), 0);

    static nint FindDialog(nint known)
    {
        // gone means gone: minimising Revit hides the dialog, which is still waiting
        if (known != 0 && IsAsk(known)) return known;
        nint found = 0;
        EnumWindows((window, _) =>
        {
            if (!IsWindowVisible(window) || !IsAsk(window)) return true;
            found = window;
            return false;
        }, 0);
        return found;
    }

    static bool IsAsk(nint window)
    {
        var text = new StringBuilder(128);
        if (!IsWindow(window) || InternalGetWindowText(window, text, text.Capacity) == 0) return false;
        if (!text.ToString().Contains(Title, StringComparison.Ordinal)) return false;
        GetWindowThreadProcessId(window, out uint id);
        try
        {
            using var process = Process.GetProcessById((int)id);
            return process.ProcessName.Equals("Revit", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { return false; }
    }

    static bool GoTo(nint dialog)
    {
        var revit = GetWindow(dialog, 4 /* GW_OWNER */);
        if (revit != 0 && IsIconic(revit)) ShowWindow(revit, 9 /* SW_RESTORE */);
        return SetForegroundWindow(dialog);
    }

    delegate bool EnumWindowsProc(nint window, nint lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, nint lParam);
    [DllImport("user32.dll")] static extern bool IsWindow(nint window);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(nint window);
    // reads the title Windows holds, so a busy Revit cannot stall the island
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int InternalGetWindowText(nint window, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("user32.dll")] static extern nint GetWindow(nint window, uint command);
    [DllImport("user32.dll")] static extern bool IsIconic(nint window);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int command);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(nint window);

    public override IEnumerable<DemoScene> GetDemoScenes()
    {
        var key = new Dictionary<string, IslandMark> { [Key] = Mark(() => false) };
        var claude = new ClaudeActivity(() => false);
        claude.Show(true, new[] { new SessionRow("Design sheets", SessionState.Working, false, TimeSpan.FromMinutes(12), 1) });
        yield return new DemoScene { Name = "revit-key-idle", State = IslandState.Idle, Marks = key };
        yield return new DemoScene { Name = "revit-key-claude", State = IslandState.Idle, Right = claude, Marks = key };
        yield return new DemoScene
        {
            Name = "revit-key-and-caps", State = IslandState.Idle, Indicator = Theme.Orange,
            Marks = new Dictionary<string, IslandMark>(key) { ["caps-lock"] = new("C", Theme.Green) },
        };
    }
}
