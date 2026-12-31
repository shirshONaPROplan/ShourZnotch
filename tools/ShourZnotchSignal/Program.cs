using System.IO.Pipes;
using System.Text.Json;
using System.Text.RegularExpressions;

// Claude Code hook -> ShourZnotch.
// Reads the hook's JSON from stdin, hands a few fields of it to ShourZnotch's named pipe and leaves.
// It never prints anything and always exits with 0, so it can neither approve nor deny anything, and it is
// gone within a second even if ShourZnotch is closed or stuck. Prompts and replies are never passed on; of a tool's input
// only the file's name (no folder, no contents) or a command's one-line description.

using var deadline = new Timer(_ => Environment.Exit(0), null, 800, Timeout.Infinite);
try { Send(args.Length >= 2 && args[0] == "--pipe" ? args[1] : "ShourZnotch.claude.main"); }
catch { }
return 0;

static void Send(string pipe)
{
    // read everything, so that Claude Code never sees a broken pipe on its side
    var input = new MemoryStream();
    using (var stdin = Console.OpenStandardInput())
    {
        var buffer = new byte[64 * 1024];
        int read;
        while ((read = stdin.Read(buffer, 0, buffer.Length)) > 0)
            if (input.Length < 16 * 1024 * 1024) input.Write(buffer, 0, read);
    }

    ReadOnlyMemory<byte> json = input.GetBuffer().AsMemory(0, (int)input.Length);
    if (json.Length >= 3 && json.Span[0] == 0xEF && json.Span[1] == 0xBB && json.Span[2] == 0xBF) json = json[3..];
    using var hook = JsonDocument.Parse(json);

    var line = new MemoryStream();
    using (var writer = new Utf8JsonWriter(line))
    {
        writer.WriteStartObject();
        foreach (var name in new[] { "hook_event_name", "session_id", "cwd", "session_title", "notification_type", "tool_name", "agent_id" })
            if (hook.RootElement.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString()!;
                writer.WriteString(name, text.Length > 1024 ? text[..1024] : text);
            }
        // only how many agents are still running when a reply ends; what they are doing is never passed on
        if (hook.RootElement.TryGetProperty("background_tasks", out var tasks) && tasks.ValueKind == JsonValueKind.Array)
            writer.WriteNumber("agents", tasks.EnumerateArray().Count(t => t.ValueKind == JsonValueKind.Object
                && t.TryGetProperty("type", out var type) && type.ValueKind == JsonValueKind.String
                && (type.GetString()!.Contains("agent") || type.GetString() == "workflow")));
        // at a usage limit: only the kind of failure and the time it lifts, never the message itself
        if (hook.RootElement.TryGetProperty("hook_event_name", out var kind) && kind.ValueKind == JsonValueKind.String && kind.GetString() == "StopFailure")
        {
            // the code says it is a limit, the message says when it lifts: look at all of them
            bool limited = false;
            var lifts = "";
            foreach (var name in new[] { "error", "error_details", "last_assistant_message" })
                if (hook.RootElement.TryGetProperty(name, out var said) && said.ValueKind == JsonValueKind.String)
                {
                    var text = said.GetString()!;
                    if (!Regex.IsMatch(text, "rate.?limit|hit your .{0,20}limit|usage limit", RegexOptions.IgnoreCase)) continue;
                    limited = true;
                    var time = Regex.Match(text, @"resets\s+(?:at\s+)?(\d{1,2}(?::\d{2})?\s?[ap]m)", RegexOptions.IgnoreCase);
                    if (time.Success) lifts = time.Groups[1].Value.Replace(" ", "").ToLowerInvariant();
                }
            if (limited) writer.WriteString("limit", lifts);
        }
        if (Detail(hook.RootElement) is { } detail) writer.WriteString("detail", detail);
        writer.WriteEndObject();
    }
    line.WriteByte((byte)'\n');
    if (line.Length > 64 * 1024) return;

    using var client = new NamedPipeClientStream(".", pipe, PipeDirection.Out, PipeOptions.CurrentUserOnly);
    client.Connect(250);
    client.Write(line.GetBuffer(), 0, (int)line.Length);
}

// "Read sidebar.tsx, 741 lines": what a finished tool did, for the pill
static string? Detail(JsonElement hook)
{
    static string? Text(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    if (Text(hook, "hook_event_name") is not "PostToolUse") return null;
    if (!hook.TryGetProperty("tool_input", out var input)) return null;
    var tool = Text(hook, "tool_name");
    if (tool is "Bash" or "PowerShell" or "Agent") return Text(input, "description");
    var verb = tool == "Read" ? "Read" : tool == "Edit" ? "Edited" : tool == "Write" ? "Wrote" : null;
    if (verb == null || Text(input, "file_path") is not { Length: > 0 } path) return null;
    var said = $"{verb} {Path.GetFileName(path)}";
    if (tool == "Read" && hook.TryGetProperty("tool_response", out var response) && response.ValueKind == JsonValueKind.Object
        && response.TryGetProperty("file", out var file) && file.ValueKind == JsonValueKind.Object
        && file.TryGetProperty("numLines", out var lines) && lines.ValueKind == JsonValueKind.Number)
        said += $", {lines.GetInt32()} lines";
    return said;
}
