# Hooks (Windows)

The macOS AgentBar hook scripts as of 1.68.1, copied and kept Windows-ready. Same
`~/.agentbar` file protocol (`docs/protocol.md` in the macOS repo is normative); the
differences are OS-specific and small:

- **Is the app up:** the app heartbeats `%USERPROFILE%\.agentbar\watcher.json`
  (`{"pid":…,"ts":…}`, every 15 s) — the same heartbeat the cross-platform CLI's
  `watch` writes, which every hook already reads. No `tasklist` spawn per event.
- **Relaunch:** the app writes its own exe path to `~/.agentbar/app-path` at startup;
  `relaunch()` starts that file with `--background` when nothing answers. macOS keeps
  `open -b`; Linux has no app to start.
- **Terminal:** `WT_SESSION` → `"WindowsTerminal"` when `TERM_PROGRAM` is unset.
- **`permission.js`** also handles `SIGBREAK`: Windows sends no `SIGTERM` to a hook
  its host kills, and an unhandled exit would strand the request file.

All writes stay atomic (`<file>.<pid>.tmp` + rename) and every hook exits fast, so a
hook never blocks its host agent. `permission.js` is the one that waits, and only while
the session already waits on the human; it always times out to the terminal prompt.

## Agents

`claude/` (also Copilot and Qwen), `codex/`, `cursor/`, `gemini/`, `antigravity/`,
`opencode/` (a plugin file), and the `agentbar report` bridges `aider/`, `goose/`,
`cline/`, `amp/`. Each directory's README says what it hears and what it can't.

## Tests

The macOS suites run unchanged against this copy (bash + node, any OS):

```bash
./scripts/test/permission-hook-test.sh
./scripts/test/bridge-hooks-test.sh
./scripts/test/opencode-plugin-test.sh
./scripts/test/contract-test.sh
```

## Updating from macOS

Copy `Scripts/hooks/` from the macOS repo over `scripts/hooks/`, then re-apply the
deltas above (`relaunch()`, `WT_SESSION`, `SIGBREAK`) and run the suites.
