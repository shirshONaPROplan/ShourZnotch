# Installing ShourZnotch (instructions for Claude Code)

Follow these in order. Ask the user before installing any other software. Windows only.

## 1. Check the PC

`dotnet --list-sdks` must show a 10.x SDK. If it does not, ask the user before installing it (`winget install Microsoft.DotNet.SDK.10`).

## 2. Get the code and build it

Use a folder in the user's profile, **not** under `AppData`:

```powershell
git clone https://github.com/shirshONaPROplan/ShourZnotch "$env:USERPROFILE\ShourZnotch"
cd "$env:USERPROFILE\ShourZnotch"
dotnet publish src\ShourZnotch.csproj -c Release -o app
dotnet publish tools\ShourZnotchSignal\ShourZnotchSignal.csproj -c Release -o app
```

Stop if either build reports an error.

## 3. Start it

```powershell
explorer.exe "$env:USERPROFILE\ShourZnotch\app\ShourZnotch.exe"
```

## 4. Connect Claude Code (hooks)

The settings file is `%USERPROFILE%\.claude\settings.json` (or `settings.json` inside `CLAUDE_CONFIG_DIR` if that is set).

1. If the file exists, copy it to `settings.json.before-shourznotch`. If it is not valid JSON, stop and change nothing.
2. Show the user what you will add, and wait for a yes.
3. **Add** one group to the list of each event below. Never replace `hooks`, an event's list, or another tool's entry. Skip an event that already names this exe.
4. Edit the file with your file-editing tool. Do not round-trip it through PowerShell's `ConvertFrom-Json | ConvertTo-Json`, which flattens nested hooks.
5. Read the file back, check it is valid JSON and that everything that was there before is still there. If not, restore the copy.

Events: `UserPromptSubmit`, `PreToolUse`, `PostToolUse`, `PostToolUseFailure`, `PermissionRequest`, `Notification`, `SubagentStart`, `SubagentStop`, `Stop`, `StopFailure`, `Interrupt`, `SessionEnd`. If your Claude Code version does not accept one of these names, leave that one out and tell the user.

The group to add (use the real user folder, with doubled backslashes):

```json
{ "hooks": [ { "type": "command",
  "command": "C:\\Users\\NAME\\ShourZnotch\\app\\shourznotch-signal.exe",
  "args": [], "timeout": 5, "async": true } ] }
```

- For `Interrupt` and `SessionEnd`, leave out `"async": true`.
- For `Notification`, add `"matcher": "permission_prompt|idle_prompt|elicitation_dialog|agent_needs_input"` to the group.

## 5. Check it works

Ask the user to send one message in a new Claude Code session. The circle to the right of the island should show moving tiles, then green eyes.

## Uninstall

Remove only the hook entries that name `shourznotch-signal.exe`, turn off **Start with Windows** in the app's Settings if it is on, quit the app, then delete the folder.
