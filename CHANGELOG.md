# Changelog

All notable changes to AgentBar for Windows are documented here. This project follows
[Semantic Versioning](https://semver.org/). Settings ▸ What's New reads the released
sections of this file from beside the exe; `Unreleased` is never shown as shipped.

## [Unreleased]

### Added

- **A Microsoft Store build.** The same app as an MSIX package (`installer/msix/`),
  made by the build workflow for x64 and arm64. Run from a package, AgentBar leaves
  updates to the Store (Check for Updates… opens the Store's updates page), starts at
  sign-in through the package's startup task, and is relaunched by hooks through its
  `agentbar.exe` alias. `docs/store.md` covers the listing and submission.
- **Code signing in the release workflow**, through SignPath Foundation's free signing
  for open source. It stays off until the project is accepted and the repository has
  the SignPath settings (`docs/signing.md`). The README now carries the code signing
  policy, and `docs/privacy.md` lists everything AgentBar sends over the network.

### Fixed

- The exe and the installers name their product and version exactly (`AgentBar`,
  `0.1.0`), without a commit hash after the version.
- `THIRD_PARTY_NOTICES.md` gave the tray icon library's license as CPOL; version 2.0.1
  is MIT.

## 0.1.0 - 2026-12-09

### Added

- **A port of AgentBar for macOS 1.68.1** to C#/.NET 8: the tray and the island (a pill
  at the top of the screen), approvals with rules you write, the sealed decision ledger
  and blast-radius chips, and the hook wiring for every agent. Of the Mac app's 201
  units, 189 are ported in full, 7 in part and 5 not at all; `PARITY.md` says which,
  and what Windows can't do. First run on Windows 11 ARM64 on 2026-12-08: it builds,
  publishes and starts there, wires Claude Code, and a permission request turns the island amber.
- **Your Day, Wrapped and Replay.** The day, week, month or year with your agents on one
  card, a replay of a session's last turn, the usage meters with a pace forecast, and
  Continue in… to carry a session that is running out of quota to another agent.
- **Extras, every one off until you switch it on:** Windows notifications for what wants
  an answer, sounds, approvals on your phone through ntfy, the launcher, `agentbar://`
  links, dropping a file onto a session, and the screenshot chip.
- **Keep PC Awake** with its triggers, Take a break (two small games and the Office), and
  Settings and Welcome windows with the same pages as on the Mac.
- **Claude's quota** in Settings ▸ Usage: a switch, Check now and Use a token…, read-only
  and off until switched on. No claude.ai sign-in window on Windows.
- **Shortcut recorders** in Settings ▸ Shortcuts: click a chord and press a new one.
- **The away recap**: "away · 3 done · 1 waiting" on the pill when you come back.
- **Clawd reacts**: eyes that follow the pointer and the session waiting on you, a poke,
  the launch wave and the finish sparkle.
- **A QR code** for the phone's subscribe link, from a small encoder with no package.
- **Antigravity transcripts** are read, so chat-only turns and `agy` CLI sessions show.
- **The Claude Code mod** ships beside the exe, so Settings ▸ Agents can wire it and the
  Claude Code band works. Every hook file now ships too, goose's `plugin.json` and
  `hooks.json` among them.
- **The cloud poller** (`scripts/cloud`) for Cursor cloud agents, Devin and Codex cloud,
  and Windows handling in the `agentbar` CLI and the aider, goose, cline and amp bridges.
- **Updates** from GitHub Releases: checked every few hours and on wake, installed at a
  quiet moment when switched on, and shown in a window only when you click Check for Updates….
- **An installer** next to the portable zip: `AgentBar-Setup-x64.exe` and
  `AgentBar-Setup-arm64.exe` install per user into `%LOCALAPPDATA%\Programs\AgentBar`
  with no admin rights, so the in-app updater still replaces the files. Start menu
  entry, an optional desktop shortcut, an optional start at sign-in (the same switch as
  the one in Settings), and an uninstaller in Settings ▸ Apps that asks before it deletes
  your data in `.agentbar`. `build.ps1` makes it when Inno Setup is installed, and a
  `v*` tag attaches both zips and both setups to the release.
- **winget manifests** for `MichalStrnadel.AgentBar` (`winget/`), filled in from the
  built setups by `scripts/release/winget.ps1`, ready to submit to winget-pkgs.

### Fixed before the first release
- The island draws each agent's mark at its own size, as on macOS, instead of squeezing a wide sprite into a square: Codex, Copilot and the single-mark agents were slivers on a high-DPI screen. A one-line row shows Copilot's mark without its working dots, and a row's time sits at the end of its title line. The tray menu's session rows show the same marks: Copilot's was two dots.
- **The island's menus stay open while agents work.** The island rebuilt its footer about once a second and on every Keep PC Awake change, and a menu hanging from the cup or ⋯ closed with the button it hung from, often before a mode could be picked. The island now waits for an open menu to close before it redraws.

- **Space Bugs, Bug Hunt and the Office play while an agent works.** The island took
  the game out and put it back on every redraw, about once a second with an agent
  working; that stopped the game's clock and took its keyboard, so Space started a
  round and then nothing moved. The game now stays put.
- **No session update is lost.** Hooks write a row by renaming a temp file over it,
  and on Windows that rename failed whenever AgentBar was reading the row at the same
  moment: the update vanished and a `.tmp` file stayed behind, so a turn could stay
  invisible ("No active sessions" while Claude was thinking). AgentBar now reads rows
  so a rename may land meanwhile, and the hooks retry a refused rename for a moment.
- **What's New says when there is no release yet** instead of "The check failed".
- **All releases on GitHub and the links in What's New open this repository**, not
  the macOS one.
- **The CLI recognizes stable Node.js paths on Windows.** `agentbar doctor` and
  the generated commands use a stable path when it resolves to the running Node.js
  interpreter. If none matches, the diagnostic gives Windows setup instructions
  — thanks @MentalOfCrow (#12).
- **The island opens when you point at it.** Only a 4-pixel strip along the top edge
  opened it, so pointing at the pill did nothing, and inside a VM window the edge could
  not be reached at all. The whole pill opens it now, after the same short dwell.
- **The pill looks like the Mac's:** the mascot, the line and the session count are
  centred as one group, the line is set in mono, and the count sits in a rounded badge.
  It is smaller too, 160 x 26: on the Mac the notch hides the top of the pill, on a bare
  Windows edge the whole 200 x 30 block showed and read as heavy.
- **A click on the island's buttons always lands.** The island redraws its rows and
  footer whenever a session ticks, about once a second while an agent works, and a click
  whose press and release fell on two builds of the same button did nothing: the Keep PC
  Awake cup answered only a right-click. Redraws now wait while a button is held.
- **The cup turns Keep PC Awake off as well as on.** With no agent working the island
  never heard that the cup had changed and kept drawing the old one; and a countdown to
  the right of the cup pushed it aside, so a second click at the same spot missed it once
  the countdown went. The island redraws on every Keep PC Awake change, and the countdown
  sits left of the cup, which no longer moves.
- **Picking Tray icon shows the icon.** Windows 11 puts every new tray icon behind the ^
  overflow, so the choice seemed to do nothing. AgentBar now brings its icon onto the
  taskbar when you pick a mode with the tray in it (and once on first launch); hide it
  again from Taskbar settings and it stays hidden until you pick the tray again.
- **Settings has its sidebar.** The page list drew nothing, so only General could be
  reached.
- **The island closes when you leave it after using a menu.** Two menus opened in a
  row could leave the island held open for good, over the window under it.
- **The welcome window fits a small screen.** Picking the island added two sections and
  pushed Quit and Close below the taskbar on a 768-pixel display. The sections scroll
  now, the buttons stay pinned at the bottom, and the window never hangs off the screen.
- **The tests pass on Windows.** They made their scratch folders in the system temp
  folder, which on Windows is under `AppData`, a place the rules never approve, and
  they joined plugin folders with `:`, which splits a drive letter.
