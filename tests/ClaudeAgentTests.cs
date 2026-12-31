using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ShourZnotch.Features.Studio;

namespace ShourZnotch.Core;

/// The count of agents at work, and the mark that shows while Claude works.
static partial class LogicMain
{
    static void ClaudeAgentTests()
    {
        var at = new DateTime(2026, 12, 24, 20, 0, 0, DateTimeKind.Utc);
        var s = new ClaudeSessions();
        ClaudeNews Send(string name, string? agent = null, int agents = 0, int second = 0) =>
            s.Hook(new HookMessage(name, "a1", "x", null, null, null, agent, agents), at.AddSeconds(second)).News;

        Send("UserPromptSubmit");
        Send("SubagentStart", "one"); Send("SubagentStart", "two"); Send("SubagentStart", "two");
        Check("agents: counted as they start, each once", s.All[0].Agents, 2);
        Send("SubagentStop", "helper-nobody-saw-start");
        Check("agents: an end that had no start is ignored", s.All[0].Agents, 2);
        Send("SubagentStop", "one");
        Check("agents: one ends", s.All[0].Agents, 1);
        Send("UserPromptSubmit", second: 5);
        Check("agents: a new prompt leaves them running", s.All[0].Agents, 1);

        Send("SubagentStart", "one");
        Check("agents: the reply ends with two still running: not finished", Send("Stop", agents: 2, second: 10), ClaudeNews.None);
        Check("agents: still working", (s.All[0].State, s.All[0].Agents), (SessionState.Working, 2));
        Check("agents: one of them ends, and that is not news", Send("SubagentStop", "two", second: 20), ClaudeNews.None);
        Check("agents: one left", (s.All[0].State, s.All[0].Agents), (SessionState.Working, 1));
        Send("SubagentStop", "one", second: 30);
        Check("agents: none left, the reply that follows finishes it", (s.All[0].Agents, Send("Stop", second: 31)), (0, ClaudeNews.Finished));
        Check("agents: finished once", Send("Stop", second: 32), ClaudeNews.None);

        Send("UserPromptSubmit", second: 40);
        Send("PermissionRequest", second: 41);
        Send("SubagentStart", "late", second: 42);
        Check("agents: one starting does not end a wait for you", s.All[0].State, SessionState.Waiting);
        Send("Stop", second: 50);
        Check("agents: a reply with nothing running clears the count", s.All[0].Agents, 0);
        Send("SessionEnd", second: 60);
        Send("SubagentStart", "ghost", second: 61);
        Check("agents: an ended session does not come back", s.All.Count, 0);

        var indicator = new ClaudeIndicator(20);
        indicator.Show(SessionState.Working);
        indicator.Show(SessionState.Working, 16);
        Check("logo: shrinks to make room for the number, not clipped", (indicator.Width, ((FrameworkElement)indicator.Children[0]).Width), (16.0, 16.0));
        indicator.Show(SessionState.Working, 20);
        Check("logo: and grows back", ((FrameworkElement)indicator.Children[0]).Width, 20.0);

        // the privacy dots: green, blue and gold, stacked in the left corner
        var island = new IslandSurface();
        var controller = new IslandController(island, new ActivityManager(System.Windows.Threading.Dispatcher.CurrentDispatcher),
            new SettingsStore(System.IO.Path.GetTempPath(), inMemory: true), System.Windows.Threading.Dispatcher.CurrentDispatcher);
        controller.Update(); island.Settle();
        controller.SetIndicator("location", Theme.Gold); controller.SetIndicator("camera", Theme.Blue); controller.SetIndicator("mic", Theme.Green);
        island.Settle();
        var spots = island.DotSpots;
        Check("dots: one column on the left", (spots["mic"].X, spots["camera"].X, spots["location"].X), (-51.0, -51.0, -51.0));
        Check("dots: microphone on top, then camera, then location", spots["mic"].Y < spots["camera"].Y && spots["camera"].Y < spots["location"].Y, true);
        controller.SetIndicator("mic", null); controller.SetIndicator("location", null); island.Settle();
        Check("dots: one alone sits in the middle of the height", Math.Round(island.DotSpots["camera"].Y - island.BodyBounds.Height / 2), 0.0);

        string hit = "";
        controller.SetMark("first", new IslandMark("\uE8D7", Colors.Blue, () => hit = "first", 0));
        controller.SetMark("second", new IslandMark("\uE88E", Colors.White, () => hit = "second", 9));
        island.Settle();
        double cx = Metrics.WindowWidth / 2, y = island.BodyBounds.Top + island.BodyBounds.Height / 2;
        string At(double x) { hit = "-"; island.MarkAt(new Point(cx + x, y))?.Invoke(); return hit; }
        Check("dots: beside them the second sign moves right of the clock", (At(-34), At(34), At(58), At(0), At(70)), ("first", "second", "second", "-", "-"));
        controller.SetIndicator("camera", null); island.Settle();
        Check("dots: gone, both signs are left of the clock again", (At(-34), At(-50), At(34)), ("first", "second", "-"));

        // a locked screen is noticed also while light mode already holds things still
        int told = 0;
        void Told() => told++;
        Decor.SetLight(true);
        Decor.Changed += Told;
        Decor.SetLocked(true); Decor.SetLocked(false);
        Decor.Changed -= Told;
        Decor.SetLight(false);
        Check("light mode: locking and unlocking still reach the logo", told, 2);
    }
}
