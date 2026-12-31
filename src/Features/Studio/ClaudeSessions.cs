using System.IO;
using System.Text.Json;

namespace ShourZnotch.Features.Studio;

public enum SessionState { Waiting, Working, Done }

/// One line from the relay.
public sealed record HookMessage(string Event, string Session, string? Folder, string? Title, string? Type, string? Tool = null, string? Agent = null, int Agents = 0, string? Limit = null, string? Detail = null)
{
    /// Null if the line is not a usable hook message.
    public static HookMessage? Parse(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            string? Read(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

            var name = Read("hook_event_name");
            var session = Read("session_id");
            if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(session) || session.Length > 100) return null;
            var folder = Read("cwd")?.TrimEnd('\\', '/');
            if (folder != null) folder = Path.GetFileName(folder) is { Length: > 0 } last ? last : folder;
            return new HookMessage(name, session, Clean(folder), Clean(Read("session_title")), Read("notification_type"),
                Clean(Read("tool_name")), Clean(Read("agent_id")),
                root.TryGetProperty("agents", out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var count) ? Math.Clamp(count, 0, 99) : 0,
                Clean(Read("limit")) ?? (Read("limit") == "" ? "" : null), Clean(Read("detail")));
        }
        catch (JsonException) { return null; }
    }

    static string? Clean(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var line = new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
        return line.Length > 60 ? line[..60] : line;
    }
}

public sealed class ClaudeSession
{
    public required string Id { get; init; }
    public string? Folder, Title;
    public SessionState State = SessionState.Working;
    public DateTime Since;        // when this state began
    public DateTime LastSeen;     // last hook or file write
    public DateTime Started;      // start of the current stretch of work
    public bool Hooked;           // reports through hooks; otherwise it is only guessed from file writes
    public bool Failed;
    /// Stopped at the usage limit: when it lifts as Claude words it ("9:40pm", or "" if it did not say), and in UTC.
    public string? Limit;
    public DateTime? LimitedUntil;
    /// The step finished last, and the one going on now, in plain words.
    public string? Did, Doing;
    /// Subagents running now, oldest first, as the SubagentStart and SubagentStop hooks report them.
    public readonly List<string> Running = new();
    /// What the end of the last reply said was still running. The session counts as working until they are done.
    // shortcut: agents stopped by hand while the chat is idle send no hook, so "working" lasts until the 30 min cleanup
    public int Background;
    public int Agents => Math.Max(Running.Count, Background);
    /// While waiting: which tool (and which subagent) asked, so that another tool finishing does not end the wait.
    public string? AskedBy, AskingAgent;
    /// The name the Claude app shows for this session, from Claude's own small session list.
    public string? AppName;
    public string Name => AppName ?? Title ?? Folder ?? "A Claude session";
}

/// Claude Code keeps one small file per running session, .claude\sessions\&lt;process id&gt;.json, with the session's
/// id and name. Only those two fields are taken; conversation files are never opened.
public static class SessionNames
{
    public static (string Id, string Name)? Parse(ReadOnlyMemory<byte> json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("sessionId", out var id) || id.ValueKind != JsonValueKind.String) return null;
            if (!root.TryGetProperty("name", out var name) || name.ValueKind != JsonValueKind.String) return null;
            var line = new string(name.GetString()!.Select(c => char.IsControl(c) ? ' ' : c).ToArray()).Trim();
            if (line.Length == 0) return null;
            return (id.GetString()!, line.Length > 60 ? line[..60] : line);
        }
        catch (JsonException) { return null; }
    }

    public static Dictionary<string, string> Read(string folder)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var file in new DirectoryInfo(folder).EnumerateFiles("*.json").Take(100))
            {
                if (file.Length > 64 * 1024) continue;
                try
                {
                    using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var buffer = new byte[(int)file.Length];
                    int read = stream.ReadAtLeast(buffer, buffer.Length, false);
                    if (Parse(buffer.AsMemory(0, read)) is var (id, name)) names[id] = name;
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return names;
    }
}

public enum ClaudeNews { None, NeedsYou, Finished, Failed, WentQuiet }

/// Every Claude Code session and what it is doing. Fed by hook messages and, for sessions without hooks, by the
/// write times of their files. No OS calls; all on one thread.
public sealed class ClaudeSessions
{
    public static readonly TimeSpan Quiet = TimeSpan.FromSeconds(120);          // file-only session: stopped writing
    public static readonly TimeSpan DoneShown = TimeSpan.FromMinutes(10);
    static readonly TimeSpan Abandoned = TimeSpan.FromMinutes(30), WaitAbandoned = TimeSpan.FromHours(4);
    static readonly TimeSpan MinimumWork = TimeSpan.FromSeconds(60);

    readonly Dictionary<string, ClaudeSession> _sessions = new(StringComparer.OrdinalIgnoreCase);
    // hooked sessions that have ended: a late write to their file must not bring them back
    readonly HashSet<string> _ended = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<ClaudeSession> All => _sessions.Values
        .OrderBy(s => s.State).ThenByDescending(s => s.Since).ToList();

    /// The session id from "project\guid.jsonl" or "project\guid\subagents\x.jsonl", relative to the projects
    /// folder; null = not a session file. Only the name is looked at.
    public static string? SessionOfFile(string relativePath)
    {
        var parts = relativePath.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2 || !relativePath.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)) return null;
        var second = parts.Length == 2 ? Path.GetFileNameWithoutExtension(parts[1]) : parts[1];
        return Guid.TryParse(second, out _) ? second : null;
    }

    /// Gives every session the name the Claude app shows for it.
    public void SetNames(IReadOnlyDictionary<string, string> names)
    {
        foreach (var s in _sessions.Values)
            if (names.TryGetValue(s.Id, out var name)) s.AppName = name;
    }

    public (ClaudeNews News, ClaudeSession? Session) Hook(HookMessage m, DateTime now)
    {
        // the user stopped the turn (Esc, or "No" to a permission prompt): nothing to announce, but the eyes turn red
        if (m.Event is "Interrupt")
        {
            if (!_sessions.TryGetValue(m.Session, out var stopped)) return (ClaudeNews.None, null);
            stopped.State = SessionState.Done;
            (stopped.Failed, stopped.Limit, stopped.LimitedUntil) = (true, null, null);
            (stopped.AskedBy, stopped.AskingAgent, stopped.Background) = (null, null, 0);
            stopped.Running.Clear();
            stopped.Since = stopped.LastSeen = now;
            return (ClaudeNews.None, stopped);
        }
        // the session closed
        if (m.Event is "SessionEnd")
        {
            _sessions.Remove(m.Session, out var gone);
            End(m.Session);
            return (ClaudeNews.None, gone);
        }

        if (m.Event is "SubagentStart" or "SubagentStop") return (ClaudeNews.None, Agent(m, now));

        SessionState? next = m.Event switch
        {
            "UserPromptSubmit" => SessionState.Working,
            "PermissionRequest" => SessionState.Waiting,
            "Notification" => m.Type switch
            {
                "permission_prompt" or "elicitation_dialog" or "agent_needs_input" => SessionState.Waiting,
                "idle_prompt" => SessionState.Done,       // "finished a while ago and nothing typed since"
                _ => null,
            },
            "PreToolUse" or "PostToolUse" or "PostToolUseFailure" => SessionState.Working,
            "Stop" => m.Agents > 0 ? SessionState.Working : SessionState.Done,
            "StopFailure" => SessionState.Done,
            _ => null,
        };
        if (next == null) return (ClaudeNews.None, null);

        _ended.Remove(m.Session);
        bool known = _sessions.TryGetValue(m.Session, out var session);
        // a session we know nothing about that only says "idle" or "tool finished" late: nothing to show
        if (!known && m.Type == "idle_prompt") return (ClaudeNews.None, null);
        if (!known) _sessions[m.Session] = session = new ClaudeSession { Id = m.Session, Since = now, Started = now, State = SessionState.Working };

        var s = session!;
        s.Hooked = true;
        s.LastSeen = now;
        s.Folder = m.Folder ?? s.Folder;
        s.Title = m.Title ?? s.Title;
        if (m.Event == "UserPromptSubmit") (s.Did, s.Doing) = (null, "Thinking");
        else if (m.Event == "PreToolUse") s.Doing = Now(m.Tool);
        else if (m.Event is "PostToolUse") (s.Did, s.Doing) = (m.Detail ?? Past(m.Tool), "Thinking");
        else if (m.Event is "PostToolUseFailure") (s.Did, s.Doing) = ("That step did not work", "Thinking");

        // idle after a question means nothing new; a tool finishing only matters while waiting or unknown
        if (m.Type == "idle_prompt" && (s.State == SessionState.Waiting || s.Agents > 0)) return (ClaudeNews.None, s);
        if (m.Event is "PostToolUse" or "PostToolUseFailure" && s.State == SessionState.Done) return (ClaudeNews.None, s);

        // the end of a reply is the truth about what still runs; a new prompt leaves the running agents alone
        if (m.Event is "Stop" or "StopFailure")
        {
            s.Background = m.Event == "Stop" ? m.Agents : 0;
            if (s.Running.Count > s.Background) s.Running.RemoveRange(0, s.Running.Count - s.Background);
        }
        var before = s.State;
        if (before == SessionState.Waiting && m.Event is "PreToolUse" or "PostToolUse" or "PostToolUseFailure"
            && s.AskedBy != null && (m.Tool != s.AskedBy || m.Agent != s.AskingAgent))
            return (ClaudeNews.None, s);            // something else finished; the question is still open
        if (next == SessionState.Waiting && m.Tool != null) { s.AskedBy = m.Tool; s.AskingAgent = m.Agent; }
        else if (next != SessionState.Waiting) s.AskedBy = s.AskingAgent = null;
        if (before == next && known) return (ClaudeNews.None, s);
        if (next == SessionState.Working && before == SessionState.Done) s.Started = now;
        s.State = next.Value;
        s.Since = now;
        s.Failed = m.Event == "StopFailure";
        s.Limit = s.Failed ? m.Limit : null;
        s.LimitedUntil = s.Limit is { Length: > 0 } words ? Lifts(words, now) : null;

        return next switch
        {
            SessionState.Waiting => (ClaudeNews.NeedsYou, s),
            SessionState.Done when known && m.Type != "idle_prompt" => (s.Failed ? ClaudeNews.Failed : ClaudeNews.Finished, s),
            _ => (ClaudeNews.None, s),
        };
    }

    static string Now(string? tool) => tool switch
    {
        "Read" => "Reading file",
        "Edit" or "Write" or "NotebookEdit" => "Editing file",
        "Bash" or "PowerShell" => "Running command",
        "Grep" or "Glob" => "Searching",
        "WebFetch" or "WebSearch" => "Searching the web",
        "Agent" or "Task" => "Starting an agent",
        _ => "Working",
    };

    static string? Past(string? tool) => tool switch
    {
        null => null,
        "Read" => "Read a file",
        "Edit" or "Write" or "NotebookEdit" => "Edited a file",
        "Bash" or "PowerShell" => "Ran a command",
        "Grep" or "Glob" => "Searched",
        "WebFetch" or "WebSearch" => "Looked on the web",
        "Agent" or "Task" => "Started an agent",
        // a connector's tool is mcp__server__name
        _ => "Used " + tool[(tool.LastIndexOf("__", StringComparison.Ordinal) is var at && at >= 0 ? at + 2 : 0)..].Replace('_', ' ').Replace('-', ' '),
    };

    /// A subagent started or ended. It changes the count only: not the state, and it is never news.
    ClaudeSession? Agent(HookMessage m, DateTime now)
    {
        if (!_sessions.TryGetValue(m.Session, out var s))
        {
            if (m.Event != "SubagentStart" || _ended.Contains(m.Session)) return null;
            _sessions[m.Session] = s = new ClaudeSession { Id = m.Session, Since = now, Started = now };
        }
        s.Hooked = true;
        s.LastSeen = now;
        s.Folder = m.Folder ?? s.Folder;
        if (m.Agent == null) return s;
        if (m.Event == "SubagentStart") { if (!s.Running.Contains(m.Agent)) s.Running.Add(m.Agent); }
        // only an agent seen starting: Claude's own small helpers also report that they ended
        else if (s.Running.Remove(m.Agent) && s.Background > s.Running.Count) s.Background--;
        return s;
    }

    /// "9:40pm" as the next such time after now (UTC in, UTC out).
    public static DateTime? Lifts(string words, DateTime now)
    {
        if (!DateTime.TryParseExact(words, new[] { "h:mmtt", "htt" }, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AllowWhiteSpaces, out var time)) return null;
        var local = now.ToLocalTime();
        var at = local.Date + time.TimeOfDay;
        if (at <= local) at = at.AddDays(1);
        return at.ToUniversalTime();
    }

    /// A session file was written. Only decides anything for sessions that do not report through hooks.
    /// A guess from file writes is believed only once the writing has gone on for a moment (opening or closing a chat
    /// writes once) and while it is still going on. Hooks are believed as they are.
    public static bool Believed(ClaudeSession s, DateTime now)
        => s.Hooked || s.LastSeen - s.Started >= TimeSpan.FromSeconds(3) && now - s.LastSeen < TimeSpan.FromSeconds(45);

    public void Written(string session, DateTime now)
    {
        if (_ended.Contains(session)) return;
        if (!_sessions.TryGetValue(session, out var s))
            _sessions[session] = s = new ClaudeSession { Id = session, Since = now, Started = now };
        s.LastSeen = now;
    }

    void End(string session)
    {
        if (_ended.Count > 500) _ended.Clear();
        _ended.Add(session);
    }

    /// Forgets what has gone stale. Returns how long a file-only session worked if the last one just went quiet.
    /// away: nobody has touched the laptop for a while, so a finished session's ten minutes have not started.
    public TimeSpan? Tick(DateTime now, bool away = false)
    {
        TimeSpan? worked = null;
        if (away) foreach (var s in _sessions.Values) if (s.Hooked && s.State == SessionState.Done) s.Since = now;
        foreach (var s in _sessions.Values.ToList())
        {
            if (s.LimitedUntil is { } lifts)
            {
                if (now < lifts) continue;                  // kept until the limit lifts
                s.Limit = null; s.LimitedUntil = null; s.Failed = false; s.Since = now;
            }
            var limit = !s.Hooked ? Quiet
                : s.State == SessionState.Done ? DoneShown
                : s.State == SessionState.Waiting ? WaitAbandoned : Abandoned;
            var from = s.Hooked && s.State == SessionState.Done ? s.Since : s.LastSeen;
            if (now - from < limit) continue;
            _sessions.Remove(s.Id);
            if (s.Hooked) End(s.Id);
            if (!s.Hooked && s.LastSeen - s.Started >= MinimumWork) worked = s.LastSeen - s.Started;
        }
        return _sessions.Values.Any(s => s.State == SessionState.Working) ? null : worked;
    }
}
