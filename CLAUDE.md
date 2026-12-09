# AgentBar for Windows — AI Instructions

Context for AI coding assistants working on this repository.

## Project
A native Windows port of AgentBar for macOS 1.68.1 (the macOS repo is the source of
truth; its `CLAUDE.md` and `docs/` hold the product rules). It shows the live status of AI
coding agents (Claude Code, Codex, Copilot, Cursor, Gemini, Qwen Code, OpenCode,
Antigravity, Devin) on two surfaces: a notification-area (tray) icon and an island pill at
the top of the screen. C#/.NET 8 + WPF; the tray is `Hardcodet.NotifyIcon.Wpf`. Node.js hook scripts
in `scripts/hooks/` write per-session JSON to `%USERPROFILE%\.agentbar\state.d\`; the app
watches that folder.

The `~/.agentbar` state/approval file layout (state JSON schema + hook behavior) is a
stable on-disk contract the hooks and the app agree on, shared with the macOS app (its
`docs/protocol.md` is normative) — keep it stable when editing hooks.

Status: compiles and the Core tests pass, but the app has **not yet run on Windows**.
`PARITY.md` maps every macOS unit to its port and lists the platform gaps; keep it true.

## Build & run
```powershell
./build.ps1                                  # publish/AgentBar.exe + publish/hooks/ + release zip
dotnet build AgentBar.sln -c Release
dotnet run --project src/AgentBar            # Windows only
dotnet test tests/AgentBar.Core.Tests        # any OS
./installer/msix/pack.ps1 -Runtime win-x64     # the Store package from publish/ (docs/store.md)
```
WPF targets `net8.0-windows10.0.19041.0` — runs on Windows only. On macOS/Linux
`dotnet build` works as a compile check (the csproj enables `EnableWindowsTargeting` off
Windows). `AgentBar.Core` is plain `net8.0`, so its tests run anywhere. The hook suites
are bash + node: `scripts/test/*-test.sh`.

## Rules
1. One file, one responsibility. Don't grow a god-object controller.
2. Two surfaces only: the tray icon (`StatusItemController`) and the island
   (`IslandController`), both fed from the same stores through `SurfaceHub` /
   `MascotDriver` / `AgentActions`; never render one from the other's code. No main
   window, no taskbar button, no heavy dependencies. `Hardcodet.NotifyIcon.Wpf` is the only
   third-party package. Every other window (Settings, Welcome, Your Day, the update
   prompt, the launcher) opens only because the person asked. The macOS `CLAUDE.md`
   rules 2 and 3 (what may appear on screen, and that nothing answers except a rule the
   human wrote) apply here word for word.
3. Hooks must never block the host agent: async, atomic writes (`tmp` + rename), exit
   fast. Sole exception: `permission.js` blocks while the session already waits on the
   human, and must always time out silently to the normal terminal prompt.
4. Keep the `~/.agentbar` JSON contract stable — the hooks and the app must agree on it.
5. Adding an agent: entry in `Core/Agents/Agent.cs`, artwork (`scripts/extract-art.js`),
   optional hook dir under `scripts/hooks/<agent>/` plus its step in `HookInstaller` and
   its events in `HookWiring` and `Fixtures/hook-wiring/cases.json`, and a row in
   `Diagnostics`. Follow the macOS change that added it; the macOS rule 5 lists the rest.
6. There's no launch-by-identity on Windows: the app writes `~/.agentbar/app-path` at
   startup and hooks relaunch it from there. Liveness is the app's heartbeat in
   `~/.agentbar/watcher.json` (`AppHeartbeat`, every 15 s), not a process lookup.

## Layout
`src/AgentBar.Core/` (net8.0, no WPF, everything testable):
- `Agents/` — the agent catalogue (`Agent.cs`).
- `Sessions/` — `Session`, `SessionStore`, signals, weight, work spans, collisions,
  stalled turns, mod reports.
- `Requests/` — `ApprovalRequest`, `RequestStore`, `AnswerWriter`.
- `Rules/`, `Ledger/`, `Blast/` — rules the human wrote, the sealed decision ledger,
  blast radius, approval batches, the demo approval, line diffs.
- `Integration/` — seams that plug Core's decisions and recap into the surfaces.
- `Surfaces/` — what the tray and island show, decided without drawing it:
  `IslandHost`, `MenuModel`, `AppMenuModel`, `AgentActions`, `MascotDriver`,
  `Presentation`, `Terminals` (`TerminalFocusRules`, `KeystrokeGate`, `ProcessAncestry`).
- `Mascot/` — Clawd's scenes, reels, personality.
- `Recap/` — Your Day, Wrapped, Replay, the receipt, history, live feed, work diff, and a
  drawing-API-neutral `Canvas`.
- `Usage/` — quotas (Claude, Codex, Copilot via `Sqlite`), pace, cost, budget,
  `RecapWiring`.
- `Extras/` — notifier, sounds, phone relay (`Phone/`), launcher, handoff, `agentbar://`
  commands, drop-to-agent, screenshot shelf, updates (`Update/`).
- `Awake/` — Keep PC Awake policy, prefs, triggers, lid-mode policy, idle.
- `Games/` — Space Bugs, Bug Hunt, the Office.
- `Settings/` — pages, toggles, welcome flow, release notes, config changes.
- `Wiring/` — `HookInstaller` (split by agent), `HookWiring`, config backups,
  `Diagnostics`, plugin inventory, Claude mod wiring.
- `Home/` (`AgentBarHome`, `AppHeartbeat`), `Json/`, `Text/`, `Watching/`, `Journal/` —
  shared plumbing.

`src/AgentBar/` (WPF, the Win32 half):
- `App.xaml.cs` — startup (`main.swift`'s job); `Surfaces/SurfaceHub.cs` owns the stores
  and both surfaces.
- `Tray/` — `StatusItemController`, `MenuBuilder`, `AppMenuRenderer`.
- `Island/` — `IslandController` (+ `.Rows`, `.Footer`, `.Game`), `IslandPanel`, views.
- `Surfaces/` — shared row/approval views, `SettingsChrome`, `Shortcuts`,
  `WindowsSurfacePlatform` (focus + keystrokes).
- `Input/` — `HotKeyCenter`, `Keyboard` (SendInput), `TerminalWindow`.
- `Rendering/` — `ArtCatalog`, `SpriteCatalog`, `IconRenderer`, `IconAnimator`;
  `Resources/art/` holds the embedded PNGs.
- `Decisions/`, `Recap/`, `Extras/`, `Awake/`, `Games/`, `Settings/`, `Welcome/` — the
  views and native calls for the matching Core areas (DPAPI stores, Media Foundation
  encoder, toasts, ntfy, power APIs).
- `Stores/` — `Autostart` (per-user Run key).

`tests/AgentBar.Core.Tests/` — xUnit, a folder per Core area (sessions, requests and
home at the root). `Fixtures/` is a copy of
the macOS repo's language-neutral `Tests/Fixtures/`.

`scripts/` — `hooks/` (the macOS hooks plus Windows deltas, see its README), `test/` (the
macOS bash suites), `cli/agentbar` (the macOS CLI, unchanged), `extract-art.js`.

## Porting workflow
- **Names follow the Swift units.** `Foo.swift` becomes `Foo.cs`; `Foo+Bar.swift` becomes
  the partial `Foo.Bar.cs`. A unit split between Core and the app keeps the name on both
  sides (`Core/Extras/SoundCenter.cs`, `App/Extras/SoundCenter.cs`). Doc comments name the
  macOS original (`macOS \`IslandRowView\``) when a type is renamed or folded in.
- **Core holds the logic, with tests.** Anything that decides goes in `AgentBar.Core`
  behind an interface or seam and gets xUnit tests; the app is drawing and Win32 calls.
  Port the Swift tests along with the code.
- **Updating from macOS:**
  1. `git log` the macOS repo since the version in `PARITY.md` / `CHANGELOG.md`.
  2. Port each changed unit to its file(s) per `PARITY.md`, with its tests.
  3. Hooks: copy `Scripts/hooks/` over `scripts/hooks/`, re-apply the deltas listed in
     `scripts/hooks/README.md`, run `scripts/test/*-test.sh`.
  4. Fixtures: copy `Tests/Fixtures/` into `tests/AgentBar.Core.Tests/Fixtures/`.
  5. Art: `node scripts/extract-art.js <macOS repo>/Sources/AgentBar/Sprites`.
  6. Update `PARITY.md` (status and gaps) and `CHANGELOG.md`.
- A gap Windows can't close is said, not faked: a comment at the code, and a line in
  `PARITY.md` ▸ Platform gaps.
