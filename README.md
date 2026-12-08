# <img src="docs/assets/app-icon.png?v=2026-09-23" width="42" alt="" align="top"> AgentBar for Windows

[![License: MIT](https://img.shields.io/badge/License-MIT-blue.svg)](LICENSE)
![Windows 10/11](https://img.shields.io/badge/Windows-10%20%2F%2011-0078D6)
![.NET 8](https://img.shields.io/badge/.NET-8-512BD4)
![status: untested on Windows](https://img.shields.io/badge/status-untested%20on%20Windows-orange)

**One approval queue for your coding agents on Windows, in the tray and at the top of
the screen.**

AgentBar is a small native Windows app that shows the live state of your AI coding
sessions: Claude Code, Codex, Gemini CLI, Cursor CLI, GitHub Copilot CLI, OpenCode, Qwen
Code and Google Antigravity. When an agent stops to ask before it runs something, the
question waits in whichever terminal it happens to be in. AgentBar is where it asks.
Every agent and every session shows up in one place, so you answer with a click instead
of hunting for the window. Nobody answers behind your back. Only you do, or a rule you
wrote yourself, and every answer is written down.

It is a port of [AgentBar for macOS](https://github.com/michalstrnadel/AgentBar)
1.68.1 to C# and .NET 8 (WPF). It uses the same `%USERPROFILE%\.agentbar` hook protocol.
[PARITY.md](PARITY.md) maps every macOS unit to its Windows counterpart and lists what
Windows can't do.

> **Status: not yet run on Windows.** The app compiles. Its logic sits in a separate
> library covered by 1902 tests, and the hook scripts pass the macOS test suites. Nobody
> has started it on a real Windows PC yet; a Windows 11 ARM VM test is next. Expect the
> first run to turn up bugs. If you try it, please
> [open an issue](https://github.com/michalstrnadel/AgentBar-Windows/issues) with what
> you saw.

Screenshots will be added once the VM test passes.

## Contents

- [Features](#features)
- [Agent support](#agent-support)
- [Requirements](#requirements)
- [Build and run](#build-and-run)
- [Hooks](#hooks)
- [Privacy and what AgentBar will not do](#privacy-and-what-agentbar-will-not-do)
- [How it works](#how-it-works)
- [Uninstall](#uninstall)
- [Helping out](#helping-out)

## Features

### Two surfaces, your pick

- **A tray icon**: an animated mascot in the notification area, with a menu of sessions.
  It plays Clawd the crab for Claude, and the Codex, Copilot and Antigravity marks for
  theirs. An amber dot means something waits on you.
- **An island**: a black pill flush with the top edge of the screen. Push the pointer
  against it and it opens into the session list. It is click-through while collapsed
  and takes the keyboard only when you ask it to.
- **Or both.** The welcome window asks on first launch and Settings changes it with no
  restart. On several monitors you can pin the island to one, or let it follow the
  pointer.
- **Hide the island** when nothing is running, or while you're away. Push the pointer
  to the top edge to peek. Anything waiting on you keeps it up.
- **While you were away**: back at the PC, the pill says what happened ("away · 3 done ·
  1 waiting") and the open island says it in full.
- **Clawd reacts** once you switch on "Let the mascot react": in the island his eyes
  follow the pointer and look toward a session waiting on you, a click on a row's mark
  pokes him, he waves when AgentBar starts and sparkles when a long task ends. With
  Windows' animations off he keeps still.

### Approvals

- **Allow, Always, Deny or Defer** without switching windows. The card shows exactly
  what is asked: the full command, or a mini-diff for an edit.
- **Blast radius**: a command that deletes, pipes into a shell, reaches the network or
  runs privileged gets a red or amber chip saying so. Allow on those has to be held
  until it fills, so a stray click answers nothing.
- **Deny with a note**: "use pnpm here, not npm". The agent reads the note as the reason
  and changes course.
- **Answer questions** when Claude offers options, and review a plan: **Keep planning**
  or approve it.
- **Allow all alike**: identical requests from several sessions are one click, and each
  is written down as your own answer.
- **The approval queue**: switch on Ctrl+Alt+Q. Then Enter allows, Delete denies, N
  denies with a note, A always-allows where that is offered, and Esc hands the keyboard
  back.
- **Global Allow / Deny**: Ctrl+Alt+A and Ctrl+Alt+D answer the newest request from any
  app. Off until switched on. Every shortcut can be re-recorded in Settings ▸ Shortcuts.
- **Keystroke approval** for agents with no decision hook. AgentBar brings the session's
  terminal forward and sends the approval key, but only while that window is in front.
- **Try an approval** in the welcome window: a made-up request you answer before any
  agent is wired. Nothing runs.

### Decisions on record

- **It remembers what you decided**, per repository: "Allowed 23× here · last Tue". After
  five matching answers, **Always** is pointed at, never pressed.
- **Rules you wrote**: Settings ▸ Rules, kept in `%USERPROFILE%\.agentbar\rules.json`.
  - A new rule starts out **watching**: it answers nothing and records what it *would*
    have done.
  - A rule that refuses may cover every repository. A rule that approves names one.
  - Before an approving rule answers, the live command is checked again. Anything
    chained, piped, redirected or elevated comes back to you, as does a destructive git
    or delete, anything reaching off the PC, or a path outside the rule's directory. No
    setting turns that off.
- **A sealed record**: every decision goes to `decisions.jsonl`, chained to the one
  before it and sealed with a key kept under Windows DPAPI. Settings ▸ Diagnostics says
  whether anyone has edited it since.
- **Your week of decisions** on Settings ▸ Approvals: the prompts that held your agents
  up longest, and **Write a rule…** for the ones you always answer the same way.
  **Export…** saves the record as a spreadsheet.

### Sessions

- Every running session with its agent's mark, project, git branch, state and elapsed
  time. Click a row to bring its terminal or app forward.
- **Over the shoulder**: the island shows the last tools a session reached for, the last
  thing it said, its subagents, its cost and its last hour as a thin strip. Point at the
  strip to see what it was doing then.
- **Collision Radar**: two sessions editing the same file both say so.
- **"quiet 12m?"** marks a working session that has said nothing for a while. It is a
  question, not a verdict.
- **New Task…** (Ctrl+Alt+Space once switched on): a project, an agent and one line of
  what you want. The agent opens in a terminal with the prompt as an argument, never as
  typed keys.
- **Continue in…**: carry a session that is running out of quota to another agent. The
  launcher opens filled in, and Enter is still yours.
- **Hand a file to an agent**: drop a file or the latest screenshot on a session. On
  Windows its path goes to the clipboard and the row says Ctrl+V (see
  [PARITY.md](PARITY.md#platform-gaps)).

### Your Day, Wrapped and Replay

- **Your Day…**: your day, week or month with your agents on one card. It shows agent
  time, the hours, your top agent, what changed in the repos and how you answered.
  Copy it, save it as a video, or print it as a receipt.
- **Year**: AgentBar Wrapped 2026, with the Agent Arena, saved as a 9:16 video.
- **Replay Last Turn…**: a Claude Code turn plays back as a little level, where errors
  are pits and waits are gates. It saves as a GIF or video, 16:9 or 9:16.
- Videos are H.264 through Media Foundation. Windows N editions without the Media
  Feature Pack get a GIF.

### Usage

- A meter per provider, showing how much is spent and how much is left. When a window
  runs out before it resets, the meter says when: "out ~15:40".
- Codex's 5-hour and weekly windows come from its own files. Copilot's spend comes from
  its session store, through the SQLite that ships with Windows.
- **Claude's quota**, off until you switch it on in Settings ▸ Usage: AgentBar asks
  Anthropic every five minutes with Claude Code's own login on this PC, or a token you
  paste with **Use a token…** (kept encrypted for your Windows account). There is no
  claude.ai sign-in window on Windows (see [PARITY.md](PARITY.md#platform-gaps)).
- **Budget**: a session that costs more than the amount you set turns its cost chip
  amber. It only flags; nothing stops.

### Extras, every one off until you switch it on

- **Windows notifications** only for what wants an answer or happened while you were
  away. Approval toasts carry Allow, Deny and a note field. Nothing is announced for
  merely finishing.
- **Sounds**: short synthesized cues, or your own files in
  `%USERPROFILE%\.agentbar\sounds`.
- **Approvals on your phone** through [ntfy](https://ntfy.sh), by default only while
  you're away.
  - Allow is offered only for a shell command that arrived whole and readable and
    reaches nothing far.
  - Everything else is Deny, or the PC.
- **`agentbar://` links** for scripts and launchers: open Your Day, focus the waiting
  session, fill in a new task. No link can approve, deny or change a setting.
- **The screenshot chip** in the open island.

### Keep PC Awake

- The cup in the island's footer, or Ctrl+Alt+K: the PC stays up while your agents
  work, for a set time, or until you say.
- It can lock the screen while you're away and sleep the PC when the agents finish.
- With the lid closed it keeps going, and when it ends the PC sleeps instead of staying
  up in your bag.
- **Awake Triggers** start it by themselves, each one off until switched on: an agent
  working, the charger, an external display, or an app running.

### Take a break

- Two small games in the island (Space Bugs and Bug Hunt), and **the Office**: every
  session at its own desk, with a raised hand on the one waiting for you.
- They open only from a click, pause when you look away, and step aside the moment an
  agent needs you.

### Updates

- Checked against GitHub Releases every four hours and after the PC wakes. When
  switched on, an update installs at a quiet moment.
- A downloaded update installs only if it is signed by the same publisher as the running
  copy. For an unsigned copy, it must match the SHA-256 the release lists.
- A window appears only after you click **Check for Updates…**.

## Agent support

| Agent | Live status | Approve from AgentBar | Hooks (auto-wired when the agent is installed) |
|---|---|---|---|
| Claude Code | full | Allow / Always / Deny / Defer, questions, plans | `<config>\settings.json`, honoring `CLAUDE_CONFIG_DIR` |
| Codex CLI | full | yes, through its hooks (Codex asks once before it runs new hooks); keystroke for sessions without them | `%USERPROFILE%\.codex\config.toml`: a hooks block, plus a `notify` line only if you have none |
| GitHub Copilot CLI | working / done / failed / approval | yes, through its `permissionRequest` hook | `%USERPROFILE%\.copilot\hooks\agentbar.json` (start a new session after install) |
| Cursor CLI | working / done | no: its hooks can refuse, not approve | `%USERPROFILE%\.cursor\hooks.json` |
| Gemini CLI | working / done | no: same reason | `%USERPROFILE%\.gemini\settings.json` |
| Qwen Code | working / done / failed | no | `%USERPROFILE%\.qwen\settings.json` |
| OpenCode | working / approval / done / failed | no, observe-only | plugin in `%USERPROFILE%\.config\opencode\plugins\` |
| Google Antigravity | working / done | keystroke | `%USERPROFILE%\.gemini\antigravity{,-cli}\hooks.json` |
| Devin | shown if something writes its rows | no | none: the optional cloud poller in `scripts/cloud/` writes Devin, Cursor cloud and Codex cloud rows |

Antigravity's chat-only turns and `agy` CLI sessions fire no hook, so AgentBar also reads
its turn transcripts under `%USERPROFILE%\.gemini\antigravity{,-cli}\brain`.

Any other tool can join through the file protocol. The `aider`, `goose`, `cline` and `amp`
bridges and the `agentbar` CLI in `scripts/` come from macOS, run no `ps` on Windows, and
are wired by hand. They are untested on Windows.

**The Claude Code mod** (`scripts/mods/claude`) ships beside the exe and is copied to
`%USERPROFILE%\.agentbar\mods\claude` on every launch, and Claude Code loads it only
once you switch on "Claude Code mod" in Settings ▸ Agents. It observes only: it records
what Claude Code allowed or refused without asking you, and its context and rate-limit
figures. The band switch in Settings ▸ Claude Code adds one line above the prompt while
another session waits on you.

## Requirements

- Windows 10 version 1903 or later, or Windows 11 (x64 or ARM64).
- [Node.js](https://nodejs.org) for the hook scripts, on `PATH` or in its usual install
  folder. Without it no hooks are wired, and Settings ▸ Diagnostics says so.
- To build: the [.NET 8 SDK](https://dotnet.microsoft.com/download). The published exe
  is self-contained and needs no runtime installed.
- Git for Windows on `PATH`, for "what changed" in Your Day.

## Build and run

There is no release yet: build from source.

```powershell
git clone https://github.com/michalstrnadel/AgentBar-Windows.git
cd AgentBar-Windows
./build.ps1                       # -> publish\AgentBar.exe, publish\hooks\, publish\AgentBar-win-x64.zip
./build.ps1 -Runtime win-arm64    # ARM64
.\publish\AgentBar.exe
```

1. AgentBar starts with the welcome window, which asks whether you want the tray icon,
   the island or both. It installs its hooks for the agents you have.
2. Open a **new** Claude Code session (hooks load at session start) and give it a task.
3. When it asks for permission, the icon turns amber and the island shows the request.
   Answer it there.

`publish\AgentBar.exe` and the `publish\hooks\` folder beside it are the whole app. The
`AgentBar-<rid>.zip` is what the in-app updater downloads; attach it to a GitHub
release. An unsigned exe triggers a SmartScreen warning on first run. Sign it with
Authenticode (`signtool`) before handing it to anyone.

For a quick build without publishing:

```powershell
dotnet build AgentBar.sln -c Release
dotnet run --project src/AgentBar
```

### On macOS or Linux

The solution compiles there as a check (the app's csproj sets `EnableWindowsTargeting`),
and the Core tests run:

```sh
dotnet build AgentBar.sln -c Release
dotnet test tests/AgentBar.Core.Tests
./scripts/test/permission-hook-test.sh    # and bridge-hooks-, opencode-plugin-, contract-, mod-test.sh
```

`.github/workflows/build.yml` runs the Core tests and `build.ps1` on `windows-latest`. It
runs only when started by hand or on a pushed `v*` tag.

## Hooks

At every launch AgentBar copies its hook scripts to `%USERPROFILE%\.agentbar\hooks\` and
wires them into each installed agent's config (see the table above). Every command names
`node` explicitly, since Windows has no shebang.

- **Idempotent**: re-running changes nothing, and your own hooks stay as they were.
- **Never clobbers**: a config it can't parse is left alone and reported in Settings ▸
  Diagnostics.
- **Backed up and reviewable**: each write keeps a copy beside the file. Settings ▸ Agents ▸
  **Show changes…** shows every write as a unified diff.
- **Reversible**: switch an agent off in Settings ▸ Agents and AgentBar removes only its
  own entries, and leaves them out from then on.

The hooks never block an agent. They write atomically and exit fast. The one exception
is `permission.js`, which waits while a session already waits on you. If AgentBar isn't
running, quits mid-wait, or nobody answers for 10 minutes (`AGENTBAR_APPROVAL_TIMEOUT`),
the agent's own terminal prompt appears exactly as before. Details:
[`scripts/hooks/README.md`](scripts/hooks/README.md).

## Privacy and what AgentBar will not do

- **Local.** Everything lives in `%USERPROFILE%\.agentbar`. No telemetry, no account.
  The only network traffic is the update check against GitHub Releases, plus ntfy if you
  switch on phone approvals and api.anthropic.com if you switch on Claude's quota.
- **Nothing answers by itself** except a rule you typed in Settings ▸ Rules. A rule is
  never derived from what an agent produced. Every firing writes a row naming the rule.
  Before an approving rule speaks, the live command is checked again. Anything the check
  doesn't understand falls through to you.
- **Nothing unfolds over the screen on its own.** There are only two surfaces, the tray
  icon and the island. The launcher appears only from a keypress, a click or a link, and
  closes when it loses focus. Settings, Welcome, Your Day and the update window open
  only when you open them. Notifications are off by default, and when on they carry
  only what wants an answer or happened while you were away.
- **No link can approve, deny, answer or change a setting.** Any web page can open an
  `agentbar://` link, so a link only fills something in.
- **Keystrokes go only into the session's own terminal**, and only while it is in front.
  A dropped file is never followed by Enter.

## How it works

Small Node.js hook scripts write one JSON file per session to
`%USERPROFILE%\.agentbar\state.d\`. The app watches that folder and draws. Permission
approvals use two more folders of the same protocol: the waiting hook writes
`requests.d\`, and the app answers into `answers.d\`. The app heartbeats `watcher.json`
every 15 seconds so a hook knows somebody can answer. It also records its own path in
`app-path` so a hook can start it again. No sockets, no services, no daemons.

The protocol is the macOS app's (`docs/protocol.md` in the
[macOS repo](https://github.com/michalstrnadel/AgentBar)), so the hooks are the same
scripts with a few Windows changes.

## Uninstall

1. Turn each agent off in Settings ▸ Agents. This removes AgentBar's entries from their
   configs.
2. Quit AgentBar from the tray.
3. Remove what remains:

   ```powershell
   reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v AgentBar /f   # if Start at login was on
   reg delete "HKCU\Software\Classes\agentbar" /f                                    # the agentbar:// link handler
   reg delete "HKCU\Software\Classes\AppUserModelId\AgentBar" /f                     # if notifications were ever on
   Remove-Item -Recurse -Force "$env:USERPROFILE\.agentbar"
   ```

4. Delete the `publish` folder or wherever you put `AgentBar.exe`.

## Helping out

The most useful thing right now is a first run on a real Windows PC. Please
[open an issue](https://github.com/michalstrnadel/AgentBar-Windows/issues) with:

- your Windows version and edition,
- which agents you have,
- what you expected and what happened,
- the contents of Settings ▸ Diagnostics, if the app gets that far.

What is ported and what is not is in [PARITY.md](PARITY.md).

## Related

- [AgentBar for macOS](https://github.com/michalstrnadel/AgentBar): the original, with a
  menu bar item and a Dynamic Island under the notch, plus a CLI for Linux.
- [agentbar-mods](https://github.com/michalstrnadel/agentbar-mods): Claude Code mods
  that work across vendors.

## License

MIT. See [LICENSE](LICENSE). Third-party components are listed in
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
