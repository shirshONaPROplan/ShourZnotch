using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Windows.Threading;
using ShourZnotch.Features.Studio;

namespace ShourZnotch.Core;

static partial class LogicMain
{
    static readonly DateTime T0 = new(2026, 12, 22, 10, 0, 0, DateTimeKind.Utc);
    static DateTime At(double seconds) => T0.AddSeconds(seconds);

    static HookMessage Hook(string name, string session = "s1", string? type = null, string? title = null, string cwd = @"C:\\work\\Library")
        => HookMessage.Parse(Encoding.UTF8.GetBytes(
            $"{{\"hook_event_name\":\"{name}\",\"session_id\":\"{session}\",\"cwd\":\"{cwd.Replace("\\", "\\\\")}\""
            + (type == null ? "" : $",\"notification_type\":\"{type}\"") + (title == null ? "" : $",\"session_title\":\"{title}\"") + "}"))!;

    static void ClaudeSessionTests()
    {
        var s = new ClaudeSessions();
        string State() => s.All.Count == 0 ? "none" : string.Join(",", s.All.Select(x => x.State.ToString()));

        Check("prompt -> working, no news", s.Hook(Hook("UserPromptSubmit"), At(0)).News, ClaudeNews.None);
        Check("working", State(), "Working");
        Check("named after its folder", s.All[0].Name, "Library");
        Check("permission -> needs you", s.Hook(Hook("PermissionRequest"), At(5)).News, ClaudeNews.NeedsYou);
        Check("one alert per wait", s.Hook(Hook("Notification", type: "permission_prompt"), At(11)).News, ClaudeNews.None);
        Check("still waiting after idle", s.Hook(Hook("Notification", type: "idle_prompt"), At(70)).News, ClaudeNews.None);
        Check("waiting", State(), "Waiting");
        s.Hook(Hook("PostToolUse"), At(80));
        Check("tool finished -> working again", State(), "Working");
        Check("a new wait alerts again", s.Hook(Hook("PermissionRequest"), At(90)).News, ClaudeNews.NeedsYou);
        s.Hook(Hook("PostToolUseFailure"), At(95));
        Check("tool failed -> working again", State(), "Working");
        Check("stop -> finished", s.Hook(Hook("Stop"), At(100)).News, ClaudeNews.Finished);
        Check("second stop says nothing", s.Hook(Hook("Stop"), At(101)).News, ClaudeNews.None);
        Check("idle after done says nothing", s.Hook(Hook("Notification", type: "idle_prompt"), At(160)).News, ClaudeNews.None);
        s.Hook(Hook("PostToolUse"), At(161));
        Check("late tool result keeps done", State(), "Done");
        s.Tick(At(100 + 599)); Check("done kept 10 minutes", State(), "Done");
        s.Tick(At(100 + 601)); Check("then forgotten", State(), "none");

        s.Hook(Hook("UserPromptSubmit"), At(0));
        Check("usage limit -> failed", s.Hook(Hook("StopFailure"), At(9)).News, ClaudeNews.Failed);
        s.Hook(Hook("SessionEnd"), At(10)); Check("session end removes", State(), "none");
        Check("idle for an unknown session shows nothing", s.Hook(Hook("Notification", "other", "idle_prompt"), At(11)).News, ClaudeNews.None);
        Check("and adds nothing", State(), "none");
        Check("unknown event ignored", s.Hook(Hook("PreCompact"), At(12)).News, ClaudeNews.None);

        s.Hook(Hook("UserPromptSubmit", title: "Sheets"), At(0));
        Check("title beats folder", s.All[0].Name, "Sheets");
        s.SetNames(new Dictionary<string, string> { ["s1"] = "Website" });
        Check("the app's name beats both", s.All[0].Name, "Website");
        s.Tick(At(600)); Check("a hooked session survives 10 quiet minutes", State(), "Working");
        s.Tick(At(1801)); Check("but not 30", State(), "none");

        s.Written("file-only", At(0)); s.Written("file-only", At(90));
        Check("file writes alone -> working", State(), "Working");
        Check("still there at 119 s quiet", s.Tick(At(209)) == null && State() == "Working", true);
        Check("quiet after 120 s, with time worked", s.Tick(At(211))?.TotalSeconds ?? 0, 90.0);

        s.Hook(Hook("PermissionRequest", "a"), At(0)); s.Hook(Hook("UserPromptSubmit", "b"), At(1)); s.Hook(Hook("Stop", "c"), At(2));
        Check("waiting listed first", s.All[0].Id, "a");

        Check("file id", ClaudeSessions.SessionOfFile(@"p\77916f51-63ae-4493-b826-45f3662534bd.jsonl"), "77916f51-63ae-4493-b826-45f3662534bd");
        Check("subagent file counts for its session", ClaudeSessions.SessionOfFile(@"p\77916f51-63ae-4493-b826-45f3662534bd\subagents\x.jsonl"), "77916f51-63ae-4493-b826-45f3662534bd");
        Check("other file ignored", ClaudeSessions.SessionOfFile(@"p\notes.txt") == null, true);
        Check("session list entry", SessionNames.Parse(Encoding.UTF8.GetBytes("{\"sessionId\":\"x\",\"name\":\"Website\",\"status\":\"busy\"}"))?.Name, "Website");
        // a denied prompt or Esc ends the turn: nothing stays stuck, nothing is announced
        var t = new ClaudeSessions();
        HookMessage Tool(string name, string tool, string? agent = null) => new(name, "s9", "x", null, null, tool, agent);
        t.Hook(Tool("PermissionRequest", "Bash"), At(0));
        Check("interrupt says nothing", t.Hook(Tool("Interrupt", ""), At(1)).News, ClaudeNews.None);
        Check("interrupt ends the wait and marks it stopped", (t.All[0].State, t.All[0].Failed), (SessionState.Done, true));
        t.Written("s9", At(2)); Check("a late write leaves it stopped", t.All[0].State, SessionState.Done);
        t.Hook(Tool("UserPromptSubmit", ""), At(3)); Check("a new prompt does", t.All.Count, 1);
        t.Hook(Tool("Interrupt", ""), At(4)); Check("interrupt stops the work and is marked", (t.All[0].State, t.All[0].Failed), (SessionState.Done, true));
        t.Hook(Tool("UserPromptSubmit", ""), At(5)); t.Hook(Tool("SessionEnd", ""), At(6));
        t.Written("s9", At(7)); Check("ended session ignores file writes", t.All.Count, 0);
        t.Hook(Tool("UserPromptSubmit", ""), At(8)); t.Hook(Tool("Stop", ""), At(9)); t.Tick(At(9 + 601));
        t.Written("s9", At(700)); Check("expired done session stays gone", t.All.Count, 0);

        t.Hook(Tool("PermissionRequest", "Bash"), At(1000));
        t.Hook(Tool("PostToolUse", "Read"), At(1001));
        Check("another tool finishing keeps it waiting", t.All[0].State, SessionState.Waiting);
        t.Hook(Tool("PostToolUse", "Bash", "agent-1"), At(1002));
        Check("a subagent's tool keeps it waiting", t.All[0].State, SessionState.Waiting);
        Check("so the 6 s notification does not alert again", t.Hook(new HookMessage("Notification", "s9", "x", null, "permission_prompt"), At(1006)).News, ClaudeNews.None);
        t.Hook(Tool("PostToolUse", "Bash"), At(1008));
        Check("the asked-for tool finishing ends the wait", t.All[0].State, SessionState.Working);
        t.Hook(new HookMessage("Notification", "s9", "x", null, "elicitation_dialog"), At(1009));
        t.Hook(Tool("PostToolUse", "Read"), At(1010));
        Check("a wait with no tool named ends with any tool", t.All[0].State, SessionState.Working);
        Check("tool name parsed", HookMessage.Parse(Encoding.UTF8.GetBytes("{\"hook_event_name\":\"PostToolUse\",\"session_id\":\"a\",\"tool_name\":\"Bash\",\"agent_id\":\"z\"}")) is { Tool: "Bash", Agent: "z" }, true);

        Check("junk hook line", HookMessage.Parse(Encoding.UTF8.GetBytes("not json")) == null, true);
        Check("hook without session", HookMessage.Parse(Encoding.UTF8.GetBytes("{\"hook_event_name\":\"Stop\"}")) == null, true);

        var b = new ClaudeSessions();
        HookMessage Stopped(int agents) => HookMessage.Parse(Encoding.UTF8.GetBytes($"{{\"hook_event_name\":\"Stop\",\"session_id\":\"s1\",\"agents\":{agents}}}"))!;
        b.Hook(Hook("UserPromptSubmit"), At(0));
        Check("reply ends with agents running: not finished", b.Hook(Stopped(2), At(10)).News, ClaudeNews.None);
        Check("still working for its agents", (b.All[0].State, b.All[0].Agents), (SessionState.Working, 2));
        b.Hook(Hook("Notification", type: "idle_prompt"), At(80));
        Check("sitting idle does not mean finished", b.All[0].State, SessionState.Working);
        Check("last agent done -> finished", b.Hook(Stopped(0), At(90)).News, ClaudeNews.Finished);
        Check("no agents left", (b.All[0].State, b.All[0].Agents), (SessionState.Done, 0));
    }

    sealed class Front : IForegroundWatcher
    {
        public string ProcessName { get; set; } = "Revit";
        public nint Hwnd => 0;
        public event EventHandler? Changed;
        public void Set(string name) { ProcessName = name; Changed?.Invoke(this, EventArgs.Empty); }
    }

    static void ClaudeFeatureTests()
    {
        var folder = Path.Combine(Path.GetTempPath(), "shourznotch-claude-test");
        Directory.CreateDirectory(Path.Combine(folder, "projects"));
        Directory.CreateDirectory(Path.Combine(folder, "sessions"));
        File.WriteAllText(Path.Combine(folder, "sessions", "1.json"), "{\"sessionId\":\"s1\",\"name\":\"Website\"}");
        var manager = new ActivityManager(Dispatcher.CurrentDispatcher);
        var front = new Front();
        var island = new FakeIsland();
        var context = new FeatureContext
        {
            Activities = manager, Island = island, Foreground = front, Settings = new SettingsStore(folder, inMemory: true),
            Services = new ServiceHub(), Dispatcher = Dispatcher.CurrentDispatcher, Log = _ => { },
            Instance = "test-" + Environment.ProcessId,
        };
        var feature = new ClaudeStatusFeature { Root = Path.Combine(folder, "projects"), SessionsFolder = Path.Combine(folder, "sessions") };
        feature.Start(context);
        try
        {
            var now = DateTime.UtcNow;
            feature.OnHook(context, Hook("UserPromptSubmit"), now);
            Check("activity shows", manager.Active.Count, 1);
            Check("priority while working", manager.Active[0].Priority, 40);
            Check("a new step draws the bubble out into a pill", manager.Active[0].CircleWidth > 100, true);
            var (centre, _, right) = ActivityManager.Arrange(manager.Active);
            Check("working: only its circle, so the pill keeps the time", (centre == null, right?.Id), (true, "claude"));
            var said = new ClaudeSessions();
            said.Hook(new HookMessage("UserPromptSubmit", "d", null, null, null), now);
            said.Hook(new HookMessage("PreToolUse", "d", null, null, null, "Read"), now);
            Check("steps: the tool now running", said.All[0].Doing, "Reading file");
            said.Hook(new HookMessage("PostToolUse", "d", null, null, null, "Read", Detail: "Read a.tsx, 55 lines"), now);
            Check("steps: what was just done, then thinking", (said.All[0].Did, said.All[0].Doing), ("Read a.tsx, 55 lines", "Thinking"));
            feature.OnHook(context, Hook("PermissionRequest"), now);
            Check("a question: a short note, nothing over the island", (island.Beside?.Text, manager.CurrentAlert == null), ("Claude needs you", true));
            var song = new Act("music", 60); var clock = new Act("timer", 80); var list = new Act("downloads", 20) { Prefers = CircleSide.Left, Satellite = true };
            manager.Register(song); manager.Register(clock); manager.Register(list); song.On(true); clock.On(true); list.On(true);
            var placed = ActivityManager.Arrange(manager.Active);
            Check("it keeps its circle however much else runs", (placed.Centre?.Id, placed.Left?.Id, placed.Right?.Id), ("timer", "downloads", "claude"));
            manager.Unregister(song); manager.Unregister(clock); manager.Unregister(list);
            island.Beside = null;
            feature.OnHook(context, Hook("Notification", type: "permission_prompt"), now);
            Check("no second note for the same wait", island.Beside == null, true);
            front.Set("claude");
            Check("waiting stays visible with Claude in front", manager.Active.Count, 1);
            feature.OnHook(context, Hook("PostToolUse"), now);
            Check("working stays with Claude in front", manager.Active.Count, 1);
            feature.OnHook(context, Hook("PermissionRequest"), now);
            Check("no note with Claude in front", island.Beside == null, true);
            front.Set("Revit");
            feature.OnHook(context, Hook("Stop"), now);
            Check("finished: only the tick in its circle", (island.Beside == null, manager.CurrentAlert == null), (true, true));
            feature.OnHook(context, Hook("SessionEnd"), now);
            Check("gone after session end", manager.Active.Count, 0);

            // end to end: the real relay program into the real pipe
            var relay = Environment.GetEnvironmentVariable("SHOURZNOTCH_RELAY");
            if (relay != null)
            {
                var pipe = "ShourZnotch.claude." + context.Instance;
                RunRelay(relay, pipe, "{\"hook_event_name\":\"UserPromptSubmit\",\"session_id\":\"e2e\",\"cwd\":\"C:\\\\x\\\\Model\",\"prompt\":\"secret words\"}");
                Pump(500);
                Check("relay message reaches the island", manager.Active.Count, 1);
            }
        }
        finally { feature.Stop(); }
    }

    static (int Code, long Ms, string Out) RunRelay(string relay, string pipe, string? stdin)
    {
        var info = new ProcessStartInfo(relay, $"--pipe {pipe}")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        var clock = Stopwatch.StartNew();
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        if (stdin != null)
        {
            try { process.StandardInput.Write(stdin); process.StandardInput.Close(); }
            catch (IOException) { }
        }
        if (!process.WaitForExit(5000)) { process.Kill(); return (-1, clock.ElapsedMilliseconds, "hung"); }
        return (process.ExitCode, clock.ElapsedMilliseconds, output.Result + error.Result);
    }

    static void RelayTests()
    {
        var relay = Environment.GetEnvironmentVariable("SHOURZNOTCH_RELAY");
        if (relay == null) { Out.AppendLine("relay tests skipped: SHOURZNOTCH_RELAY not set"); return; }
        var name = "ShourZnotch.test." + Environment.ProcessId;
        const string hook = "{\"hook_event_name\":\"PermissionRequest\",\"session_id\":\"abc\",\"cwd\":\"C:\\\\x\",\"tool_name\":\"Bash\",\"tool_input\":{\"command\":\"secret\"}}";
        var times = new List<string>();
        void Quick(string what, (int Code, long Ms, string Out) r)
        {
            times.Add($"{what} {r.Ms} ms");
            Check(what + ": exit 0", r.Code, 0);
            Check(what + ": prints nothing", r.Out, "");
            Check(what + ": under 1 s", r.Ms < 1000, true);
        }

        RunRelay(relay, name, hook);                                // first start from disk is slower
        Quick("ShourZnotch closed", RunRelay(relay, name, hook));
        Quick("junk input", RunRelay(relay, name, "not json at all"));
        Quick("stdin never closed", RunRelay(relay, name, null));
        using (var frozen = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0))
            Quick("ShourZnotch frozen (never reads)", RunRelay(relay, name, hook));
        using (var busy = new NamedPipeServerStream(name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0))
        using (var other = new NamedPipeClientStream(".", name, PipeDirection.Out))
        {
            other.Connect(500);
            Quick("ShourZnotch frozen (pipe taken)", RunRelay(relay, name, hook));
        }

        var lines = new System.Collections.Concurrent.BlockingCollection<string>();
        using (new SignalPipe(name, b => lines.Add(Encoding.UTF8.GetString(b)), _ => { }))
        {
            Pump(100);
            var huge = hook.Replace("\"secret\"", "\"" + new string('x', 400_000) + "\"");
            Quick("400 KB of tool input", RunRelay(relay, name, huge));
            Check("line arrives", lines.TryTake(out var line, 2000), true);
            Check("has the session", line?.Contains("\"session_id\":\"abc\"") ?? false, true);
            Check("has no tool input", line != null && !line.Contains("tool_input") && !line.Contains("xxxx"), true);
            Quick("normal", RunRelay(relay, name, hook));
            lines.TryTake(out line, 2000);
            Check("no command text passed on", line != null && !line.Contains("secret"), true);
            RunRelay(relay, name, "{\"hook_event_name\":\"Stop\",\"session_id\":\"abc\",\"background_tasks\":["
                + "{\"type\":\"subagent\",\"description\":\"secret job\"},{\"type\":\"shell\",\"command\":\"secret\"}]}");
            lines.TryTake(out line, 2000);
            Check("running agents are counted", line?.Contains("\"agents\":1") ?? false, true);
            Check("their descriptions are not passed on", line != null && !line.Contains("secret"), true);
            RunRelay(relay, name, "{\"hook_event_name\":\"StopFailure\",\"session_id\":\"abc\",\"error\":\"rate_limit\","
                + "\"last_assistant_message\":\"You've hit your 5-hour limit \\u00b7 resets 9:40pm (Asia/Kolkata) secret\"}");
            lines.TryTake(out line, 2000);
            Check("a usage limit: the time it lifts is passed on", line?.Contains("\"limit\":\"9:40pm\"") ?? false, true);
            Check("and nothing of the message", line != null && !line.Contains("secret") && !line.Contains("5-hour"), true);
        }
        Out.AppendLine("relay: " + string.Join(", ", times));
    }
}
