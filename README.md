# <img src="docs/assets/app-icon.png?v=2026-09-23" width="42" alt="" align="top"> AgentBar for Windows

[![Release](https://img.shields.io/github/v/release/michalstrnadel/AgentBar-Windows?include_prereleases&label=release)](https://github.com/michalstrnadel/AgentBar-Windows/releases)
[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![Windows 10 / 11](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D6)
![x64 and ARM64](https://img.shields.io/badge/arch-x64%20%7C%20ARM64-555)
![.NET 8 WPF](https://img.shields.io/badge/.NET%208-WPF-512BD4)
![status: early](https://img.shields.io/badge/status-early-orange)

**See every AI coding agent on your Windows PC in one place, and answer their permission
requests with one click: Claude Code, Codex, GitHub Copilot CLI, Cursor, Gemini CLI and
more, in the system tray and a pill at the top of the screen.**

When Claude Code or Codex stops to ask before it runs a command, the question waits in
whichever terminal it happens to be in. AgentBar is where it asks. Every agent and every
session shows up in one list, with its project, branch and state, so you approve or deny
from the tray instead of hunting for the window. Nothing answers behind your back: only
you do, or a rule you wrote yourself, and every answer is written down.

<p align="center">
  <img src="docs/assets/media/island-approval.gif" width="720" alt="Recorded on Windows 11: Claude Code asks to run 'git push origin main'. The pill at the top of the screen turns amber and says approve?; pointing at it opens the island with the request, a git push chip, and Deny and Hold to Allow. The pointer holds Allow until it fills, the request is answered and the island folds back into the pill, with Codex, Copilot and Gemini sessions still listed">
</p>
<p align="center"><sub>Recorded on Windows 11: Claude Code asks to push, the island shows it, Allow is held until it fills.</sub></p>

AgentBar for Windows is a native port of [AgentBar for macOS](https://github.com/michalstrnadel/AgentBar)
1.68.1, written in C# with .NET 8 and WPF. It is a small, self-contained exe, installed
per user or run from a folder: no admin rights, no service, no account, no telemetry.

> **Status: early.** AgentBar for Windows first ran on Windows 11 ARM64 on 2026-12-08: it
> builds, starts, wires Claude Code, and a Claude Code permission request shows up in the
> island and is answered there. The logic sits in a separate library covered by about
> 1,900 tests, and the hook scripts pass the macOS test suites. It has not yet been tried
> widely on x64 hardware or on Windows 10, so expect rough edges. If something breaks,
> please [open an issue](https://github.com/michalstrnadel/AgentBar-Windows/issues/new/choose).

## Contents

- [What it does](#what-it-does)
- [Install](#install)
- [Quick start](#quick-start)
- [Features](#features)
- [Supported agents](#supported-agents)
- [How it works](#how-it-works)
- [Privacy and security](#privacy-and-security)
- [Code signing policy](#code-signing-policy)
- [FAQ](#faq)
- [Uninstall](#uninstall)
- [Contributing](#contributing)
- [Related projects](#related-projects)

## What it does

- **Live status for every coding agent.** Each Claude Code, Codex, Copilot, Cursor,
  Gemini, Qwen Code, OpenCode and Antigravity session, with its project, git branch,
  state and elapsed time. An amber dot means something waits on you.
- **Approve Claude Code, Codex and Copilot permissions from one place.** Allow, Always,
  Deny or Defer, with the full command or a mini-diff of the edit in front of you.
  Risky commands (deletes, pipes into a shell, network, elevation) are marked and need a
  held click.
- **Rules you write.** Refuse a class of commands everywhere, or approve one in a single
  repository. A new rule only watches until you trust it. Every decision goes to a
  sealed record you can check.
- **Windows notifications only when they matter.** A toast for a request that wants an
  answer or for what happened while you were away. Nothing for an agent merely
  finishing a turn. Off until you switch it on.
- **Keep PC Awake while agents work**, your day with your agents on one card, phone
  approvals through ntfy, and two small games for the wait. All of it optional.

## Install

Four ways in, all per user and without admin rights. The installer, winget and the zip
update themselves from GitHub Releases (see [Updates](#updates)); the Store updates its
own copy.

### winget

```powershell
winget install MichalStrnadel.AgentBar
```

This works once the package is accepted into the winget repository. It runs the same
installer as below, silently.

### Installer (recommended)

Download `AgentBar-Setup-x64.exe` (or `AgentBar-Setup-arm64.exe` on an ARM64 PC) from the
[Releases page](https://github.com/michalstrnadel/AgentBar-Windows/releases) and run it.
It installs into `%LOCALAPPDATA%\Programs\AgentBar`, adds AgentBar to the Start menu,
and can add a desktop shortcut and start AgentBar when you sign in (the same switch as
**Start AgentBar when you sign in** in Settings). It is removed from Settings ▸ Apps like any other app.

### Microsoft Store

Coming: the Store build is ready and waits for its listing. It is the same app, signed by
the Store, so Windows shows no warning when it starts, and the Store installs its
updates. [docs/store.md](docs/store.md) says what differs.

### Portable zip

Download `AgentBar-win-x64.zip` (or `AgentBar-win-arm64.zip`) from the
[Releases page](https://github.com/michalstrnadel/AgentBar-Windows/releases), unzip it
anywhere you can write to, and run `AgentBar.exe`. Keep `hooks\` and `mods\` beside it.

### Build from source

You need Windows 10 version 1903 or later (or Windows 11), the
[.NET 8 SDK](https://dotnet.microsoft.com/download) and
[Node.js](https://nodejs.org) (the hook scripts run on it).

```powershell
git clone https://github.com/michalstrnadel/AgentBar-Windows.git
cd AgentBar-Windows
./build.ps1                       # x64   -> publish\AgentBar.exe, publish\hooks\, publish\AgentBar-win-x64.zip
./build.ps1 -Runtime win-arm64    # ARM64 -> publish\AgentBar-win-arm64.zip
.\publish\AgentBar.exe
```

With [Inno Setup](https://jrsoftware.org/isinfo.php) 6.3 or later installed
(`winget install JRSoftware.InnoSetup`), `build.ps1` also makes the installer,
`publish\AgentBar-Setup-x64.exe` (or `-arm64`), from `installer\AgentBar.iss`.

The published exe is self-contained and needs no .NET runtime installed.
`publish\AgentBar.exe` and the `hooks\` and `mods\` folders beside it are the whole app;
keep them together. An unsigned exe triggers a SmartScreen warning on first run.

### Requirements

- Windows 10 version 1903 or later, or Windows 11, on x64 or ARM64.
- Node.js on `PATH` or in its usual install folder. Without it no hooks are wired, and
  Settings ▸ Diagnostics says so.
- Git for Windows on `PATH`, for "what changed" in Your Day (optional).

## Quick start

1. Start `AgentBar.exe`. The welcome window asks whether you want the **tray icon**, the
   **island** (a pill at the top of the screen) or **both**, and offers **Try an
   approval**: a made-up request you can answer before any agent is wired.
2. AgentBar wires its hooks into the agents it finds. Open a **new** Claude Code (or
   Codex, Copilot, …) session, since hooks load when a session starts, and give it a
   task.
3. When the agent asks for permission, the icon turns amber and the island shows the
   request. Answer it there. If AgentBar is not running, the agent's own terminal
   prompt appears exactly as before.

## Features

### Two surfaces, your pick

- **A tray icon**: an animated mascot in the notification area, with a menu of sessions.
  It plays Clawd the crab for Claude, and the Codex, Copilot and Antigravity marks for
  theirs. Windows 11 hides new tray icons behind the ^ overflow; AgentBar brings its own
  onto the taskbar when you pick the tray.
- **An island**: a black pill flush with the top edge of the screen. Point at it and it
  opens into the session list. It is click-through while collapsed and takes the
  keyboard only when you ask it to.
- **Or both.** Settings changes it without a restart. On several monitors you can pin
  the island to one, or let it follow the pointer.
- **Hide the island** when nothing is running, or while you're away. Anything waiting on
  you keeps it up.
- **While you were away**: back at the PC, the pill says what happened ("away · 3 done ·
  1 waiting") and the open island says it in full.

<p align="center">
  <img src="docs/assets/media/tray-menu.png" width="560" alt="The AgentBar tray menu on Windows 11: three sessions (Codex editing api, Copilot thinking in docs-site, Gemini done in api), Today, Your Day, New Task, Open, the global shortcut, icon colour, sounds, Keep PC Awake, Appearance, Diagnostics, Settings, Check for Updates with version 0.1.0, Send Feedback and Quit; the pill with three agent marks sits at the top of the screen">
</p>

### Approvals

- **Allow, Always, Deny or Defer** without switching windows. The card shows exactly what
  is asked: the full command, or a mini-diff for an edit.
- **Blast radius**: a command that deletes, pipes into a shell, reaches the network or
  runs elevated gets a red or amber chip. Allow on those has to be held until it fills,
  so a stray click answers nothing.
- **Deny with a note**: "use pnpm here, not npm". The agent reads the note as the reason
  and changes course.
- **Answer questions** when Claude offers options, and review a plan: **Keep planning**
  or approve it.
- **Allow all alike**: identical requests from several sessions are one click, each
  written down as your own answer.
- **Keyboard**: the approval queue (Ctrl+Alt+Q) puts Enter on Allow, Delete on Deny and
  Esc on handing the keyboard back. Ctrl+Alt+A and Ctrl+Alt+D answer the newest request
  from any app. All off until switched on, and re-recordable in Settings ▸ Shortcuts.
- **Keystroke approval** for agents with no decision hook: AgentBar brings the session's
  terminal forward and sends the approval key, only while that window is in front.

### Rules and the decision record

- **It remembers what you decided**, per repository: "Allowed 23× here · last Tue".
- **Rules you wrote**, in Settings ▸ Rules (`%USERPROFILE%\.agentbar\rules.json`). A new
  rule starts out **watching**: it answers nothing and records what it *would* have
  done. A rule that refuses may cover every repository; a rule that approves names one.
  Before an approving rule answers, the live command is checked again, and anything
  chained, piped, redirected, elevated, destructive or outside the rule's directory
  comes back to you. No setting turns that off.
- **A sealed record**: every decision goes to `decisions.jsonl`, chained to the one
  before it and sealed with a key kept under Windows DPAPI. Settings ▸ Diagnostics says
  whether anyone has edited it since.
- **Your week of decisions**: the prompts that held your agents up longest, **Write a
  rule…** for the ones you always answer the same way, and **Export…** to a spreadsheet.

<p align="center">
  <img src="docs/assets/media/settings-tour.gif" width="720" alt="A tour of AgentBar's Settings on Windows 11, one page at a time: General, Approvals with the week of decisions, Rules, Agents, Keep Awake, Awake Triggers, Usage, Notifications, Shortcuts, Phone, Claude Code, Diagnostics and What's New">
</p>
<p align="center"><sub>Settings, page by page: Approvals keeps your week of decisions, Rules is where a rule is written.</sub></p>

### Sessions

- Click a row to bring its terminal or editor forward.
- **Over the shoulder**: the last tools a session reached for, the last thing it said,
  its subagents, its cost and its last hour as a thin strip.
- **Collision Radar**: two sessions editing the same file both say so.
- **"quiet 12m?"** marks a working session that has said nothing for a while.
- **New Task…** (Ctrl+Alt+Space once switched on): a project, an agent and one line of
  what you want. The agent opens in a terminal with the prompt as an argument.
- **Continue in…**: carry a session that is running out of quota to another agent.
- **Hand a file to an agent**: drop a file or the latest screenshot on a session; its
  path goes to the clipboard and the row says Ctrl+V.

### Usage and cost

- A meter per provider, with a forecast: when a window runs out before it resets, the
  meter says when ("out ~15:40").
- Codex's 5-hour and weekly windows come from its own files; Copilot's spend comes from
  its session store.
- **Claude's quota**, off until you switch it on in Settings ▸ Usage, read with Claude
  Code's own login on this PC or a token you paste (kept encrypted for your Windows
  account).
- **Budget**: a session that costs more than the amount you set turns its cost chip
  amber. It only flags; nothing stops.

### Your Day, Wrapped and Replay

- **Your Day…**: your day, week or month with your agents on one card: agent time, top
  agent, what changed in the repos and how you answered. Copy it, save it as a video, or
  print it as a receipt.
- **AgentBar Wrapped 2026**, with the Agent Arena, saved as a 9:16 video.
- **Replay Last Turn…**: a Claude Code turn plays back as a little level, where errors are
  pits and waits are gates. Saves as a GIF or video.

### Extras, every one off until you switch it on

- **Windows notifications** for what wants an answer or happened while you were away.
  Approval toasts carry Allow, Deny and a note field.
- **Sounds**: short synthesized cues, or your own files in
  `%USERPROFILE%\.agentbar\sounds`.
- **Approvals on your phone** through [ntfy](https://ntfy.sh), by default only while
  you're away. Allow is offered only for a shell command that arrived whole and readable
  and reaches nothing far; everything else is Deny, or the PC.
- **`agentbar://` links** for scripts and launchers: open Your Day, focus the waiting
  session, fill in a new task. No link can approve, deny or change a setting.

### Keep PC Awake

- The cup in the island's footer, or Ctrl+Alt+K: the PC stays up while your agents work,
  for a set time, or until you say.
- It can lock the screen while you're away and sleep the PC when the agents finish. With
  the lid closed it keeps going, and when it ends the PC sleeps instead of staying up in
  your bag.
- **Awake Triggers** start it by themselves, each off until switched on: an agent
  working, the charger, an external display, or an app running.

<p align="center">
  <img src="docs/assets/media/keep-awake.gif" width="640" alt="The island on Windows 11: a click on the cup in its footer turns Keep PC Awake on for an hour and a countdown appears beside it; a right-click opens its modes (While Agents Work, 15 or 30 minutes, 1 or 2 hours, until 18:00, indefinitely, Keep Screen On), For 2 Hours is picked and the countdown starts again at 1:59:59">
</p>

### Take a break

- Two small games in the island (Space Bugs and Bug Hunt), and **the Office**: every
  session at its own desk, with a raised hand on the one waiting for you. They open only
  from a click and step aside the moment an agent needs you.

<p align="center">
  <img src="docs/assets/media/space-bugs.gif" width="380" alt="Space Bugs in the island: picked from the joystick menu, rows of pixel bugs, the ship moving and firing, the score climbing">
  <img src="docs/assets/media/bug-hunt.gif" width="380" alt="Bug Hunt in the island: a pixel meadow with a tree, a bug flies up, a shot hits it for 1000 points, the next one gets away and the dog laughs">
</p>

### Updates

- Checked against GitHub Releases every four hours and after the PC wakes. A downloaded
  update installs only if it is signed by the same publisher as the running copy, or,
  for an unsigned copy, matches the SHA-256 the release lists. A window appears only
  after you click **Check for Updates…**.

## Supported agents

| Agent | Live status | Approve from AgentBar | Hooks (wired automatically when the agent is installed) |
|---|---|---|---|
| Claude Code | full | Allow / Always / Deny / Defer, questions, plans | `<config>\settings.json`, honoring `CLAUDE_CONFIG_DIR` |
| Codex CLI | full | yes, through its hooks (Codex asks once before it runs new hooks); keystroke for sessions without them | `%USERPROFILE%\.codex\config.toml` |
| GitHub Copilot CLI | working / done / failed / approval | yes, through its `permissionRequest` hook | `%USERPROFILE%\.copilot\hooks\agentbar.json` |
| Cursor CLI | working / done | no: its hooks can refuse, not approve | `%USERPROFILE%\.cursor\hooks.json` |
| Gemini CLI | working / done | no: same reason | `%USERPROFILE%\.gemini\settings.json` |
| Qwen Code | working / done / failed | no | `%USERPROFILE%\.qwen\settings.json` |
| OpenCode | working / approval / done / failed | no, observe-only | plugin in `%USERPROFILE%\.config\opencode\plugins\` |
| Google Antigravity | working / done | keystroke | `%USERPROFILE%\.gemini\antigravity{,-cli}\hooks.json`, plus its turn transcripts |
| Devin, Cursor cloud, Codex cloud | shown if something writes their rows | no | the optional cloud poller in [`scripts/cloud/`](scripts/cloud/README.md) |

Any other tool can join through the file protocol. The `aider`, `goose`, `cline` and
`amp` bridges and the `agentbar` CLI in `scripts/` come from macOS and are wired by hand;
they are untested on Windows.

**The Claude Code mod** (`scripts/mods/claude`) ships beside the exe. Claude Code loads it
only once you switch it on in Settings ▸ Agents. It observes only, and its band adds one
line above Claude Code's prompt while another session waits on you.

## How it works

Small Node.js hook scripts write one JSON file per session to
`%USERPROFILE%\.agentbar\state.d\`. The app watches that folder and draws. A permission
request uses two more folders: the waiting hook writes `requests.d\`, and the app answers
into `answers.d\`. The app heartbeats `watcher.json` every 15 seconds so a hook knows
somebody can answer, and records its own path in `app-path` so a hook can start it
again. No sockets, no services, no daemons.

At every launch AgentBar copies its hooks to `%USERPROFILE%\.agentbar\hooks\` and wires
them into each installed agent's config:

- **Idempotent**: re-running changes nothing, and your own hooks stay as they were.
- **Never clobbers**: a config it can't parse is left alone and reported in Settings ▸
  Diagnostics.
- **Backed up and reviewable**: each write keeps a copy beside the file, and Settings ▸
  Agents ▸ **Show changes…** shows every write as a diff.
- **Reversible**: switch an agent off in Settings ▸ Agents and AgentBar removes only its
  own entries.

The hooks never block an agent. The one that waits, `permission.js`, waits only while a
session already waits on you. If AgentBar isn't running, quits mid-wait, or nobody
answers for 10 minutes (`AGENTBAR_APPROVAL_TIMEOUT`), the agent's own terminal prompt
appears exactly as before. Details: [`scripts/hooks/README.md`](scripts/hooks/README.md).

The protocol is the macOS app's (`docs/protocol.md` in the
[macOS repo](https://github.com/michalstrnadel/AgentBar)), so the hooks are the same
scripts with a few Windows changes. [PARITY.md](PARITY.md) maps every macOS unit to its
Windows counterpart and lists what Windows can't do.

## Privacy and security

- **Local.** Everything lives in `%USERPROFILE%\.agentbar`. No telemetry, no account. No
  session content leaves the PC unless you switch on phone approvals. The other network
  traffic is the update check against GitHub Releases, and api.anthropic.com only if you
  switch on Claude's quota. The [privacy policy](docs/privacy.md) lists all of it.
- **Nothing answers by itself** except a rule you typed in Settings ▸ Rules. A rule is
  never derived from what an agent produced. Every firing writes a row naming the rule.
  Anything the safety check doesn't understand falls through to you.
- **Nothing unfolds over the screen on its own.** There are two surfaces, the tray icon
  and the island. Settings, Welcome, Your Day and the update window open only when you
  open them. Notifications are off by default.
- **No link can approve, deny, answer or change a setting.** Any web page can open an
  `agentbar://` link, so a link only fills something in.
- **Keystrokes go only into the session's own terminal**, and only while it is in front.
  A dropped file is never followed by Enter.

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by
[SignPath Foundation](https://signpath.org). (Being set up: releases are signed once the
application is accepted. Until then they are unsigned, see the FAQ.)

- **Committers and reviewers:** [Michal Strnadel](https://github.com/michalstrnadel).
  Changes from anyone else come in as pull requests and are reviewed before they land.
- **Approvers:** [Michal Strnadel](https://github.com/michalstrnadel). Every signing
  request is approved by hand.
- Only files built from this repository by its GitHub Actions workflow
  (`.github/workflows/build.yml`) are signed: `AgentBar.exe` and the installers.
- **Privacy:** see the [privacy policy](docs/privacy.md). AgentBar has no telemetry. It
  checks GitHub for updates, and talks to Anthropic or an ntfy server only if you switch
  those on.

## FAQ

**Does it work with Claude Code on Windows?**
Yes. AgentBar wires its hooks into Claude Code's `settings.json` (honoring
`CLAUDE_CONFIG_DIR`), shows every Claude Code session, and answers its permission
requests, questions and plan reviews from the tray or the island. Start a new Claude Code
session after AgentBar has wired it.

**Can I approve Codex or Copilot CLI requests too?**
Yes. Codex CLI and GitHub Copilot CLI are answered through their own hooks. Cursor and
Gemini CLI hooks can only refuse, so AgentBar shows their status but cannot approve for
them.

**Is this the Mac app?**
No. It is a separate, native Windows app (C#, .NET 8, WPF) ported from
[AgentBar for macOS](https://github.com/michalstrnadel/AgentBar) 1.68.1. The two share
the hook scripts and the `~/.agentbar` file protocol, and the Mac app stays the source
of truth for how things behave. The Mac app has a menu bar item and a Dynamic Island
under the notch; this one has a tray icon and a pill at the top of the screen.

**Does it run on Windows 10?**
It targets Windows 10 version 1903 or later and Windows 11. So far it has been run on
Windows 11; reports from Windows 10 are welcome.

**Does it run on ARM64?**
Yes. `./build.ps1 -Runtime win-arm64` builds a native ARM64 exe, and the first run was
on Windows 11 ARM64.

**Do I need the .NET runtime?**
No. The published exe is self-contained. You need the .NET 8 SDK only to build it.

**Do I need Node.js?**
Yes. The hook scripts that report each session to AgentBar run on Node.js, so it has to
be installed even if your agents themselves don't need it.

**What about agents running inside WSL?**
Not yet. An agent in WSL writes its state to the Linux home folder, which the Windows app
does not watch. Help with this is welcome.

**Why does Windows show a SmartScreen warning?**
Neither the installer nor the exe is signed yet, so SmartScreen does not know them.
Choose **More info ▸ Run anyway**, or build it yourself. Free signing through SignPath
Foundation is being set up, and the Store build is signed by the Store; see
[docs/signing.md](docs/signing.md). A release lists the SHA-256 of each file, so you can
check a download with `Get-FileHash` before you run it.

**Does AgentBar send my code anywhere?**
No. See [Privacy and security](#privacy-and-security).

## Uninstall

First, whichever way you installed it: turn each agent off in Settings ▸ Agents. That
removes AgentBar's entries from the agents' own configs; neither the uninstaller nor
deleting the folder edits them.

**Installed with the installer or winget:** remove AgentBar in Settings ▸ Apps ▸
Installed apps (or `winget uninstall MichalStrnadel.AgentBar`). It quits AgentBar,
removes the program, its shortcuts, Start at login, the `agentbar://` link handler and
the notification registration, and then asks whether to delete your data in
`%USERPROFILE%\.agentbar` too (settings, rules, the decision ledger, history); the answer
it starts on is No.

**Portable zip:**

1. Quit AgentBar from the tray.
2. Remove what remains:

   ```powershell
   reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v AgentBar /f   # if Start at login was on
   reg delete "HKCU\Software\Classes\agentbar" /f                                    # the agentbar:// link handler
   reg delete "HKCU\Software\Classes\AppUserModelId\AgentBar" /f                     # if notifications were ever on
   Remove-Item -Recurse -Force "$env:USERPROFILE\.agentbar"
   ```

3. Delete the folder that holds `AgentBar.exe`.

## Contributing

Bug reports from real Windows PCs are the most useful thing right now. Please include
your Windows version, x64 or ARM64, which agents you use, and the output of Settings ▸
Diagnostics ▸ **Copy report**.
[Open an issue](https://github.com/michalstrnadel/AgentBar-Windows/issues/new/choose).

Code is welcome too. [CONTRIBUTING.md](CONTRIBUTING.md) covers building, tests, the
project layout and the few rules the app keeps. Issues labelled
[`good first issue`](https://github.com/michalstrnadel/AgentBar-Windows/labels/good%20first%20issue)
are a good place to start.

## Related projects

- [AgentBar for macOS](https://github.com/michalstrnadel/AgentBar): the original, with a
  menu bar item and a Dynamic Island under the notch, plus a CLI for Linux.
- [agentbar-mods](https://github.com/michalstrnadel/agentbar-mods): a marketplace of
  Claude Code mods that work across vendors.

## License

MIT. See [LICENSE](LICENSE). Third-party components and marks are listed in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md). Claude, Codex, Copilot, Cursor, Gemini
and the other names belong to their owners; AgentBar is not affiliated with them.
