# ShourZnotch

A Dynamic Island-style pill for Windows that shows what Claude Code is doing: working, needs you, or done.

![Three Claude Code sessions in the island](docs/sessions.png)

## Give this to your Claude Code

Copy this into Claude Code on your Windows PC:

```
Install ShourZnotch from https://github.com/shirshONaPROplan/ShourZnotch. Read INSTALL.md first and follow it. Read the code before you build it, and show me what you will change in my Claude settings before you change it.
```

It builds the app on your own PC from this source. There is no ready-made `.exe` to trust.

## What the small circle means

| You see | It means |
|---|---|
| Two white eyes, blinking | Claude is not working |
| Moving tiles | Claude is working ![working](docs/working.png) |
| Two red eyes | It needs you, or it was stopped ![needs you](docs/needs-you.png) |
| Two green eyes | The task is finished ![done](docs/done.png) |

Rest the pointer on the circle to see what Claude is doing. Click it for every session by name. At a usage limit it shows when you can go on.

## What else is in it

- Music now playing, with sound bars and a progress ring
- Downloads and recent files, a month calendar, a file shelf to drop things on
- Clipboard history with search and pins
- A card for new screenshots and exported pictures or PDFs
- Camera, microphone and location dots
- Battery, Bluetooth, USB (with eject), network and Caps Lock notes
- A reminder to stand up and to look away from the screen
- For design work: a render-saved notice, a submission countdown, a warning when Revit or D5 are close to running out of memory

**On from the start:** clipboard history, the Downloads and recent-files circle, the screenshot and export cards, and the standing-up reminder. Turn any of them off under right-click, then Settings. The app also takes the shortcut Ctrl+Alt+Space (or Ctrl+Alt+Shift+Space if that is taken) to open its panel.

**Off until you switch them on** (right-click, then Settings): the volume and brightness bars, Notes, and the System page. The volume bar uses a keyboard hook for the volume keys and can turn headphones down to 35%. The brightness bar hides Windows' own pop-up.

## You need

- Windows 11, 64-bit (the project targets Windows 10 2004 and later, but it has only been used on Windows 11)
- The [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Claude Code, for the Claude circle

## Install by hand

See [INSTALL.md](INSTALL.md). It is written for Claude Code, and a person can follow it too.

## What it reads and changes

- **It makes no internet connections.** There is no networking code in it.
- **Claude Code hooks** run a small helper, `shourznotch-signal.exe`. Claude Code hands the helper the whole hook message. The helper passes on to the island only: the event name, session id and title, folder path, notification type, tool name, agent id and count, the time a usage limit lifts, and a file's name or a command's one-line description. It does not pass on your prompts, Claude's replies, commands or file contents. It prints nothing, so it cannot approve or deny anything.
- It reads session names from `.claude\sessions` and watches when files in `.claude\projects` change.
- The helper talks to the island over a local pipe that only your Windows account can open.
- **Clipboard history** is kept in memory and cleared when the app closes. Items you pin are saved, encrypted for your Windows account. Items that password managers mark as private are not kept.
- It reads your Downloads folder and recent files, and notices new screenshots and exports. Each feature has its own switch in Settings.
- Settings and notes are saved in the `app\data` folder. **Start with Windows** is off unless you turn it on.

## Uninstall

In this order:

1. Remove the entries that name `shourznotch-signal.exe` from `%USERPROFILE%\.claude\settings.json` (or ask Claude Code to).
2. Turn off **Start with Windows** in Settings, if you turned it on.
3. Right-click the island and choose **Quit**.
4. Delete the folder.

## Known limits

- Clicking "go to Claude" opens the Claude desktop app, not a terminal window.
- A custom `CLAUDE_CONFIG_DIR` is not read for session names.
- It has been used on one laptop. Other screen setups are less tried.
- The see-through mode over browser tabs works with Chrome only.
- Windows' volume pop-up still shows while an administrator program is in front.

## Build and test

```powershell
.\test.ps1       # behaviour tests
.\publish.ps1    # builds into app\
```

## Licence and notices

MIT, see [LICENSE](LICENSE).

This is an unofficial personal project. It is not affiliated with or endorsed by Anthropic, Apple, Spotify, Google, Autodesk or D5. Claude and Claude Code are Anthropic's; other product names belong to their owners.
