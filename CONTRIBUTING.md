# Contributing to AgentBar for Windows

Thanks for helping. AgentBar is small on purpose, and this guide is short for the same
reason. The most useful contribution right now is a bug report from a real Windows PC;
the second most useful is a fix for one.

## Reporting a bug

[Open a bug report](https://github.com/michalstrnadel/AgentBar-Windows/issues/new?template=bug_report.yml).
The form asks for what makes a report actionable:

- **Windows version and edition** (`winver`, for example "Windows 11 Pro 24H2" or
  "Windows 10 22H2"), and whether it is a VM.
- **x64 or ARM64.**
- **How you got AgentBar**: winget, the installer, a release zip, or `build.ps1` from
  which commit.
- **Which agents** you use, and their versions if you know them.
- **The Diagnostics report**: Settings ▸ Diagnostics ▸ **Copy report**, pasted into the
  issue. It says which hooks are wired, whether Node.js was found, and what AgentBar
  could not read. Look it over before you paste it; it holds paths from your PC.
- What you did, what you expected, what happened. A screenshot of the island or tray
  helps more than a description of it.

Please don't post tokens, ntfy topic names or the contents of `.credentials.json`.

## Building

You need:

- Windows 10 version 1903 or later, or Windows 11, to run the app.
- The [.NET 8 SDK](https://dotnet.microsoft.com/download). The app targets
  `net8.0-windows10.0.19041.0`; `AgentBar.Core` and the tests target plain `net8.0`.
- [Node.js](https://nodejs.org) for the hook scripts, and bash for their test suites
  (Git Bash works on Windows).

```powershell
./build.ps1                                  # publish\AgentBar.exe + publish\hooks\ + publish\AgentBar-win-x64.zip
./build.ps1 -Runtime win-arm64               # the same for ARM64
dotnet build AgentBar.sln -c Release         # a quick build without publishing
dotnet run --project src/AgentBar            # run from source (Windows only)
```

On macOS or Linux the solution still compiles as a check (the app's csproj sets
`EnableWindowsTargeting`), and the Core tests run there too. Only running the app needs
Windows.

## Running the tests

```powershell
dotnet test tests/AgentBar.Core.Tests        # xUnit, any OS
```

```bash
./scripts/test/permission-hook-test.sh       # Claude hook protocol
./scripts/test/contract-test.sh              # no failure path approves
./scripts/test/bridge-hooks-test.sh          # cursor, gemini, antigravity, codex bridges
./scripts/test/opencode-plugin-test.sh       # the OpenCode plugin
./scripts/test/mod-test.sh                   # the Claude Code mod (needs `claude`)
node --test scripts/cloud/test/*.test.js     # the cloud poller
```

A pull request that changes the hooks or the answer path should run
`permission-hook-test.sh` and `contract-test.sh`. One that changes `AgentBar.Core`
should add or extend its xUnit tests.

`.github/workflows/build.yml` runs the Core tests and `build.ps1` (both architectures,
zips and installers) on `windows-latest`,
but only when started by hand or on a release tag, so a pull request is not built
automatically. Say in the PR what you ran and on which machine.

## Developing tips

- **Quit any other AgentBar first.** Two copies running at once both watch and write
  `%USERPROFILE%\.agentbar\state.d\` and overwrite each other's rows.
- **Hook changes need a relaunch.** AgentBar copies its hooks to
  `%USERPROFILE%\.agentbar\hooks\` on every launch, so an edit made there is overwritten.
  Edit `scripts/hooks/`, rebuild, relaunch.
- **`AGENTBAR_HOME`** set to an absolute path moves AgentBar's whole state folder, for the
  app and the hooks, so a dev copy never touches your real sessions, rules or decision
  record. It does not move the agents' own configs.
- **You can drive the app without an agent.** Everything it shows comes from JSON files
  in `state.d\`, `requests.d\` and `answers.d\`. The protocol is `docs/protocol.md` in the
  [macOS repo](https://github.com/michalstrnadel/AgentBar).

## Project layout

```
src/AgentBar.Core/        net8.0, no WPF: everything that decides, all of it tested
  Agents/ Sessions/ Requests/ Rules/ Ledger/ Blast/ Surfaces/ Recap/ Usage/
  Extras/ Awake/ Games/ Settings/ Wiring/ Home/ Watching/ ...
src/AgentBar/             the WPF app: drawing and Win32 calls
  Tray/ Island/ Surfaces/ Input/ Rendering/ Settings/ Welcome/ ...
tests/AgentBar.Core.Tests xUnit, a folder per Core area; Fixtures/ is shared with macOS
scripts/hooks/            the Node.js hook scripts (the macOS ones plus Windows deltas)
scripts/test/             the bash + node hook suites
scripts/cloud/            optional poller for Cursor cloud, Devin and Codex cloud
scripts/cli/agentbar      the cross-platform CLI from macOS
scripts/mods/claude       the Claude Code mod
```

[CLAUDE.md](CLAUDE.md) has the full layout. [PARITY.md](PARITY.md) maps every macOS unit
to the Windows file that ports it, and lists what Windows can't do.

Two conventions to follow:

- **Core decides, the app draws.** Logic goes into `AgentBar.Core` behind an interface or
  seam, with tests. `src/AgentBar` is views and native calls.
- **Names follow the macOS units.** `Foo.swift` becomes `Foo.cs`, `Foo+Bar.swift` becomes
  the partial `Foo.Bar.cs`. When a type is renamed, its doc comment names the macOS
  original.

## The rules

These are the rules the app keeps. A pull request that breaks one will be asked to
change, however useful it is.

1. **One file, one responsibility.** Don't grow a god-object controller.
2. **Two surfaces, and nothing appears on its own.** The tray icon
   (`StatusItemController`) and the island (`IslandController`), both fed from the same
   stores; never render one from the other's code. No main window, no taskbar button.
   Every other window (Settings, Welcome, Your Day, the update prompt, the launcher)
   opens only because the person asked. Notifications are off by default and carry only
   what wants an answer or what happened while the person was away.
3. **Nothing answers by itself.** Every decision comes from the person: a click, a key
   they pressed, a tap on their phone. The one exception is a rule the person typed in
   Settings ▸ Rules, and every firing of it is written down. A rule is never derived from
   anything an agent produced, and no `agentbar://` link may approve, deny, answer or
   change a setting.
4. **Hooks never block the agent.** Async, atomic writes (`tmp` + rename), exit fast.
   The one exception, `permission.js`, waits only while the session already waits on
   the person, and always times out silently to the agent's own terminal prompt.
5. **Keep the `~/.agentbar` file contract stable.** The hooks, this app, the macOS app
   and the CLI all read it.
6. **No heavy dependencies.** `Hardcodet.NotifyIcon.Wpf` is the only third-party package.
   A new one needs a good reason in the PR.
7. **A gap Windows can't close is said, not faked**: a comment at the code and a line in
   `PARITY.md` ▸ Platform gaps.

The macOS repo's [CLAUDE.md](https://github.com/michalstrnadel/AgentBar/blob/main/CLAUDE.md)
spells out rules 2 and 3 in full, feature by feature; they apply here word for word.

### Adding an agent

An agent AgentBar doesn't know yet still shows up: any agent id renders with a monogram
and its name, so a bridge that calls `agentbar report` needs no C#. A native entry needs
the agent in `Core/Agents/Agent.cs`, its artwork (`scripts/extract-art.js`), a hook
folder under `scripts/hooks/<agent>/` with its step in `HookInstaller`, its events in
`HookWiring` and `Fixtures/hook-wiring/cases.json`, and a row in `Diagnostics`. Follow the
macOS change that added it.

## Pull requests

- **Conventional Commits** for the title and commits: `feat:`, `fix:`, `docs:`,
  `refactor:`, `test:`, `build:`, `ci:`, `chore:`, `perf:`, `style:`. A scope is welcome:
  `fix(island): …`.
- Keep a PR to one change. A small reviewable diff lands faster than a large one.
- Update `CHANGELOG.md` under `Unreleased` for anything a user would notice, in plain
  words, and end your entry with `— thanks @your-handle (#PR)`.
- Update `PARITY.md` if you port a unit or close a gap.
- Say what you tested and where: Windows version, x64 or ARM64, VM or not.

## License

By contributing you agree that your work is released under the [MIT License](LICENSE).
