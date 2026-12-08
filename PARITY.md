# Parity with AgentBar for macOS

A map from every unit of the macOS app (`Sources/AgentBar/*.swift` in
[AgentBar](https://github.com/michalstrnadel/AgentBar), version 1.68.1) to the Windows
files that port it.

How to read it:

- Paths starting `Core/` are under `src/AgentBar.Core/`: net8.0, no WPF, covered by the
  xUnit tests in `tests/AgentBar.Core.Tests` (1806 tests, run on macOS).
- Paths starting `App/` are under `src/AgentBar/`, the WPF app (net8.0-windows).
- **full**: everything the macOS unit does is ported.
- **partial**: ported, with what is missing named.
- **not ported**: left out, with the reason. Where Windows has nothing to port to, the
  row says "no equivalent".

**None of this has run on Windows yet.** "Full" means the code is there, compiles, and its
logic is tested. It does not mean anyone has seen it work on a real PC. The first run is
a Windows 11 ARM VM test, still to come.

Totals: **201 units**. 179 full, 14 partial, 8 not ported.

## Hooks and the file protocol

The hook scripts are not Swift units. `scripts/hooks/` is the macOS `Scripts/hooks/` from
1.68.1, with the Windows changes listed in [`scripts/hooks/README.md`](scripts/hooks/README.md):
`app-path` relaunch, `WT_SESSION`, `SIGBREAK`. The macOS bash suites in `scripts/test/`
run against them unchanged.

| macOS unit | Windows | Status |
|---|---|---|
| AgentBarHome | Core/Home/AgentBarHome.cs, Core/Home/AppHeartbeat.cs | full. Windows has no `pgrep`, so the app heartbeats `watcher.json` and writes `app-path` for relaunches |
| AnswerWriter | Core/Requests/AnswerWriter.cs | full |
| ApprovalRequest | Core/Requests/ApprovalRequest.cs | full |
| RequestStore | Core/Requests/RequestStore.cs | full |
| StrictJSON | Core/Json/StrictJSON.cs, Core/Json/JsonRead.cs | full |
| JournalLock | Core/Journal/JournalLock.cs | full |
| ModReport | Core/Sessions/ModReport.cs | full |
| ModSidecars | Core/Sessions/ModSidecars.cs | full |
| AntigravityWatcher | none | not ported. Antigravity rows come from its hooks only, so chat-only turns and `agy` CLI sessions, which fire no hook, are not seen |
| CoworkWatcher | none | not ported. It reads the Claude desktop app's macOS session folders; Cowork sessions do not appear on Windows |

## Sessions

| macOS unit | Windows | Status |
|---|---|---|
| Agents | Core/Agents/Agent.cs, App/Rendering/SpriteCatalog.cs, App/Rendering/ArtCatalog.cs | full. The same nine agents; Open names a Start-menu app and exe instead of a bundle id |
| Session | Core/Sessions/Session.cs | full |
| SessionStore | Core/Sessions/SessionStore.cs, Core/Watching/FolderWatch.cs, Core/Watching/ProcessProbe.cs | full |
| SessionSignals | Core/Sessions/SessionSignals.cs | full |
| StalledTurn | Core/Sessions/StalledTurn.cs | full |
| TaskProgress | Core/Sessions/TaskProgress.cs | full |
| Weight | Core/Sessions/Weight.cs, Core/Sessions/WeightReader.cs | full |
| WorkSpans | Core/Sessions/WorkSpans.cs | full |
| BackgroundWork | Core/Sessions/BackgroundWork.cs | full |
| AutoModeBlock | Core/Sessions/AutoModeBlock.cs | full |
| Collisions | Core/Sessions/Collisions.cs | full |
| CollisionMarker | Core/Sessions/CollisionMarker.cs | full |
| Comeback | Core/Sessions/Comeback.cs | full |
| Flyby | Core/Sessions/Flyby.cs | full |
| QuietWatch | Core/Surfaces/SessionText.cs | full |
| EmptyState | Core/Surfaces/SessionText.cs | full |
| ContextGauge | Core/Usage/ContextGauge.cs | full |
| ContextTrend | Core/Usage/ContextTrend.cs | full |
| CodexRollout | Core/Usage/CodexRollout.cs | full |
| Terminals | Core/Surfaces/Terminals.cs | full |
| ProcessAncestry | Core/Surfaces/Terminals.cs, App/Surfaces/WindowsSurfacePlatform.cs | full |
| KeystrokeGate | Core/Surfaces/Terminals.cs, App/Surfaces/WindowsSurfacePlatform.cs | full |
| KeystrokeApprover | App/Surfaces/WindowsSurfacePlatform.cs, App/Input/Keyboard.cs, App/Input/TerminalWindow.cs | full. `SendInput` into the session's window, gated on that window being in front |
| TerminalFocus | Core/Surfaces/Terminals.cs (`TerminalFocusRules`), App/Surfaces/WindowsSurfacePlatform.cs | partial. Brings the terminal's window forward, never a tab: no Windows host can select a tab and confirm it did |
| TmuxFocus | none | no equivalent. tmux does not run natively on Windows |
| SessionWindow | none | not ported. It only serves Clawd's gaze toward a waiting session (`MascotEyes`), which is not ported either |
| LookingAt | Core/Extras/LookingAt.cs, App/Extras/ExtrasNative.cs | full |

## Island

| macOS unit | Windows | Status |
|---|---|---|
| IslandController | App/Island/IslandController.cs, Core/Surfaces/IslandHost.cs | full |
| IslandController+Composing | App/Island/IslandController.cs, Core/Surfaces/IslandHost.cs | full |
| IslandController+Footer | App/Island/IslandController.Footer.cs | full |
| IslandController+Game | App/Island/IslandController.Game.cs | full |
| IslandController+Layout | App/Island/IslandController.cs, App/Island/IslandPanel.cs, Core/Surfaces/IslandShape.cs | full |
| IslandController+Menu | App/Island/IslandController.Footer.cs | full |
| IslandController+Queue | App/Island/IslandController.cs, Core/Surfaces/IslandHost.cs | full |
| IslandController+Rows | App/Island/IslandController.Rows.cs | full |
| IslandController+Visibility | App/Island/IslandController.cs, Core/Surfaces/IslandHost.cs | partial. Hover, dwell, peek and hide rules are there; the "away · 1 waiting · 3 done" line is not ticked (see `AwayRecap`) |
| IslandApprovalView | App/Island/IslandApprovalView.cs | full |
| IslandCollisionNote | App/Island/IslandQuestionViews.cs | full |
| IslandContentView | App/Island/IslandContentView.cs | full |
| IslandInk | App/Island/IslandInk.cs, Core/Surfaces/Palette.cs | full |
| IslandMascot | App/Island/IslandViews.cs | partial. Only the short pulse when a turn finishes; no gaze, poke, launch wave or sparkle |
| IslandPanel | App/Island/IslandPanel.cs | full |
| IslandPillView | App/Island/IslandViews.cs | full |
| IslandQuestionViews | App/Island/IslandQuestionViews.cs | full |
| IslandRowView | App/Island/IslandViews.cs, Core/Surfaces/IslandRowText.cs | full |
| IslandScreen | Core/Surfaces/IslandVisibility.cs, App/Island/IslandPanel.cs | full |
| IslandShape | Core/Surfaces/IslandShape.cs | full |
| IslandVisibility | Core/Surfaces/IslandVisibility.cs | full |
| DisplayPicker | App/Island/IslandViews.cs, Core/Surfaces/IslandVisibility.cs | full |
| TodayStripView | App/Island/IslandViews.cs | full |
| HoldButton | App/Island/HoldButton.cs | full |
| MascotEyes | none | not ported. Clawd's eyes do not follow the pointer or the waiting session |

## Tray (the macOS menu bar item)

| macOS unit | Windows | Status |
|---|---|---|
| StatusItemController | App/Tray/StatusItemController.cs | full. A notification-area icon (`Hardcodet.NotifyIcon.Wpf`) with a context menu |
| MenuBuilder | App/Tray/MenuBuilder.cs, Core/Surfaces/MenuModel.cs | full |
| MenuBuilder+Collisions | App/Tray/MenuBuilder.cs | full |
| MenuBuilder+Inline | App/Tray/MenuBuilder.cs | full |
| MenuBuilder+Marks | App/Tray/MenuBuilder.cs | full |
| MenuBuilder+Refresh | App/Tray/MenuBuilder.cs (`UpdateInPlace`) | full |
| AppMenuModel | Core/Surfaces/AppMenuModel.cs, App/Surfaces/AppMenuActions.cs | full |
| AppMenuRenderer | App/Tray/AppMenuRenderer.cs | full |
| AgentActions | Core/Surfaces/AgentActions.cs, App/Surfaces/WindowsSurfacePlatform.cs | full |
| Presentation | Core/Surfaces/Presentation.cs, App/Surfaces/SurfaceHub.cs | full |
| IconColor | Core/Surfaces/Presentation.cs | full |
| IconRenderer | App/Rendering/IconRenderer.cs | full |
| MascotDriver | Core/Surfaces/MascotDriver.cs, App/Surfaces/MascotRenderer.cs | full |
| MascotReel | Core/Mascot/MascotReel.cs, App/Rendering/IconAnimator.cs | full |
| MascotPersonality | Core/Mascot/MascotPersonality.cs | partial. The decisions are ported and tested; the app uses only the finish pulse (`IslandMascot`) |
| ClawdScene | Core/Mascot/ClawdScene.cs, Core/Mascot/ClawdSceneArt.cs | full |
| Tempo | Core/Surfaces/Tempo.cs | full |
| SessionRowView | App/Surfaces/RowViews.cs, Core/Surfaces/SessionRowContent.cs | full |
| TimelineStripView | App/Surfaces/RowViews.cs | full |
| UsageMeterView | App/Surfaces/RowViews.cs, Core/Usage/UsageMeterRows.cs | full |
| ApprovalButtonsRow | App/Surfaces/ApprovalViews.cs | full |
| KeyEquivalentsMenu | none | no equivalent. It exists because AppKit text fields learn copy and paste from a main menu; WPF text boxes have them built in |

## Settings and the welcome window

| macOS unit | Windows | Status |
|---|---|---|
| SettingsWindow | App/Settings/SettingsWindow.cs, SettingsWindow.Pages.cs, SettingsWindow.Agents.cs, Core/Settings/SettingsPages.cs, Core/Settings/SettingsToggles.cs | partial. Shortcuts show fixed chords with an on/off switch, no recorder. The Usage page has no switch for Claude's quota, no "Use a token…" and no claude.ai sign-in |
| SettingsWindow+WhatsNew | App/Settings/SettingsWindow.WhatsNew.cs | full |
| SettingsChrome | App/Surfaces/SettingsChrome.cs | full |
| WelcomeWindow | App/Welcome/WelcomeWindow.cs, App/Welcome/PresentationPreview.cs, Core/Settings/WelcomeFlow.cs | full |
| AgentsPage | Core/Settings/AgentsPage.cs, App/Settings/SettingsWindow.Agents.cs | full |
| ApprovalSelfTest | Core/Settings/ApprovalSelfTest.cs | full |
| ConfigChangesSheet | App/Settings/ConfigChangesSheet.cs, Core/Settings/ConfigChanges.cs | full |
| DiagnosticsView | App/Settings/DiagnosticsView.cs | full |
| ReleaseNotes | Core/Settings/ReleaseNotes.cs | full |
| ReleaseNotesView | App/Settings/ReleaseNotesView.cs | full |
| MarkdownLite | Core/Settings/MarkdownLite.cs | full |
| ModBandPrefs | Core/Settings/ModBandPrefs.cs | full |
| PhonePage | App/Settings/PhonePage.cs | partial. The subscribe link is text with a copy button; no QR code |
| HotKeyCenter | App/Input/HotKeyCenter.cs, App/Surfaces/Shortcuts.cs, Core/Surfaces/ShortcutPrefs.cs | partial. `RegisterHotKey` with five fixed chords (Ctrl+Alt+A, D, Q, Space, K); they cannot be changed |
| Haptics | none | no equivalent. Force Touch trackpad feedback; Windows has no general API for it |

## Decisions

| macOS unit | Windows | Status |
|---|---|---|
| DecisionLedger | Core/Ledger/DecisionLedger.cs, Core/Integration/DecisionWiring.cs, Core/Integration/DecisionSeams.cs | full |
| LedgerSeal | Core/Ledger/LedgerSeal.cs, App/Decisions/DpapiLedgerKeyStore.cs | full. The seal key is kept with DPAPI instead of the Keychain |
| LedgerVerify | Core/Ledger/LedgerVerify.cs | full |
| DecisionWeek | Core/Ledger/DecisionWeek.cs | full |
| DecisionWeekView | App/Decisions/DecisionWeekView.cs | full |
| AnsweredWithoutYou | Core/Ledger/AnsweredWithoutYou.cs, App/Decisions/AnsweredWithoutYouView.cs | full |
| ClaudeDecisionIngest | Core/Ledger/ClaudeDecisionIngest.cs | full |
| RuleEngine | Core/Rules/RuleEngine.cs, Core/Rules/RulePath.cs, Core/Rules/RuleText.cs | full |
| RulesStore | Core/Rules/RulesStore.cs | full |
| RulesView | App/Decisions/RulesView.cs | full |
| RuleSheet | App/Decisions/RuleSheet.cs | full |
| RuleSuggestions | Core/Rules/RuleSuggestions.cs | full |
| RuleSuggestionsView | App/Decisions/RuleSuggestionsView.cs | full |
| BlastRadius | Core/Blast/BlastRadius.cs | full |
| BlastChipsView | App/Surfaces/ApprovalViews.cs | full |
| ApprovalContextView | App/Surfaces/ApprovalViews.cs, Core/Blast/ApprovalContextLines.cs | full |
| ApprovalBatch | Core/Blast/ApprovalBatch.cs | full |
| DemoApproval | Core/Blast/DemoApproval.cs | full |
| LineDiff | Core/Blast/LineDiff.cs | full |

## Recap and usage

| macOS unit | Windows | Status |
|---|---|---|
| DayLog | Core/Recap/DayLog.cs | full |
| DayWrap | Core/Recap/DayWrap.cs | full |
| WrapWindow | App/Recap/WrapWindow.cs, App/Recap/WrapCardView.cs | full |
| WrapWindow+Replay | App/Recap/WrapWindow.Replay.cs, App/Recap/ReplayPane.cs | full |
| WrapRenderer | Core/Recap/WrapRenderer.cs, Core/Recap/Canvas.cs, App/Recap/WpfCanvas.cs | full |
| WrapStyle | Core/Recap/WrapStyle.cs | full |
| WrapDemo | Core/Recap/WrapDemo.cs, Core/Recap/WrapDemo.Year.cs | full |
| WrapExport | App/Recap/WrapExport.cs, App/Recap/RecapEncoder.cs, Core/Recap/WrapExportPlan.cs | full. Media Foundation H.264; GIF where Windows has no encoder |
| Wrapped | Core/Recap/Wrapped.cs | full |
| WrappedRenderer | Core/Recap/WrappedRenderer.cs | full |
| WrappedView | App/Recap/WrappedView.cs, App/Recap/WrapWindow.Wrapped.cs | full |
| WrappedExport | App/Recap/WrappedExport.cs | full. GIF where Windows has no H.264 encoder |
| AgentArena | Core/Recap/AgentArena.cs | full |
| ReceiptRenderer | Core/Recap/ReceiptRenderer.cs | full |
| ReplayTurn | Core/Recap/ReplayTurn.cs, App/Recap/RecapReplay.cs | full |
| ReplayLevel | Core/Recap/ReplayLevel.cs | full |
| ReplayRenderer | Core/Recap/ReplayRenderer.cs, App/Recap/ReplayView.cs | full |
| ReplayMenu | Core/Recap/ReplayMenu.cs, App/Extras/HandoffMenu.cs | full |
| ReplayExport | App/Recap/ReplayExport.cs, Core/Recap/ReplayExportPlan.cs | full. GIF where Windows has no H.264 encoder |
| AwayRecap | Core/Recap/AwayRecap.cs | partial. Ported and tested in Core, but nothing in the app ticks `AwayWatch`, so the pill never shows it |
| HistoryDigest | Core/Recap/HistoryDigest.cs | full |
| HistoryStore | Core/Recap/HistoryStore.cs | full |
| LiveFeed | Core/Recap/LiveFeed.cs | full |
| LiveFeedView | App/Recap/LiveFeedView.cs | full |
| SessionTimeline | Core/Recap/SessionTimeline.cs | full |
| TimelinePeek | Core/Recap/TimelinePeek.cs | full |
| WorkDiff | Core/Recap/WorkDiff.cs | full |
| UsageCenter | Core/Usage/UsageCenter.cs, Core/Usage/UsageCenter.Compact.cs, Core/Usage/Sqlite.cs, Core/Usage/RecapWiring.cs | full. Copilot's session store is read through the system `winsqlite3.dll` |
| UsagePace | Core/Usage/UsagePace.cs | full |
| ClaudeQuota | Core/Usage/ClaudeQuota.cs, App/Recap/DpapiClaudeSecretStore.cs | partial. Reads Claude Code's `.credentials.json`, but no switch in Settings turns it on, so Claude gets no quota bar |
| ClaudeLiveQuota | Core/Usage/ClaudeLiveQuota.cs | full |
| ClaudeWeb | Core/Usage/ClaudeWeb.cs | partial. The client is ported; the claude.ai sign-in window (WebView2) is not, so it never connects |
| CodexFeed | Core/Usage/CodexFeed.cs | full |
| CostBudget | Core/Usage/CostBudget.cs | full |
| CostText | Core/Usage/CostText.cs | full |

## Extras

| macOS unit | Windows | Status |
|---|---|---|
| Notifier | Core/Extras/Notifier.cs, App/Extras/WindowsToasts.cs, App/Extras/ExtrasHost.cs | partial. Windows toasts with Allow, Deny and a note field; a press counts only while AgentBar runs (no COM activator) |
| SoundCenter | Core/Extras/SoundCenter.cs, App/Extras/SoundCenter.cs | full |
| SoundPack | Core/Extras/SoundPack.cs | full |
| PhoneRelay | Core/Extras/Phone/PhoneRelay.cs, PhoneRelayEngine.cs, PhoneRelayPrefs.cs, App/Extras/Phone/PhoneRelayHost.cs, NtfyTransport.cs, DpapiPhoneTokenStore.cs | full |
| Launcher | Core/Extras/Launcher.cs, Core/Extras/LauncherPanelState.cs | full |
| LauncherPanel | App/Extras/LauncherPanel.cs | full |
| Handoff | Core/Extras/Handoff.cs, App/Extras/HandoffMenu.cs | full |
| URLCommands | Core/Extras/URLCommands.cs, App/Extras/UrlProtocol.cs | full. `agentbar://` registered per user under `HKCU\Software\Classes`, handed to the running copy over a named pipe |
| DropToAgent | Core/Extras/DropToAgent.cs, App/Extras/DropToAgentHost.cs | partial. Never pastes: with no verified tab, the paths go to the clipboard and the row says Ctrl+V |
| ScreenshotShelf | Core/Extras/ScreenshotShelf.cs, App/Extras/ScreenshotChip.cs | full. Reads the Screenshots known folder |
| UpdateChecker | Core/Extras/Update/UpdateEngine.cs, Core/Extras/Update/UpdateRelease.cs, App/Extras/Update/UpdateChecker.cs | full |
| UpdateInstallation | Core/Extras/Update/UpdateInstallation.cs, App/Extras/Update/UpdateStaging.cs | full |
| UpdatePrompt | App/Extras/Update/UpdatePrompt.cs, Core/Extras/Update/UpdatePromptContent.cs | full |
| UpdateSignature | Core/Extras/Update/UpdateSignature.cs, App/Extras/Update/UpdateSignatureNative.cs | full. Pins the running exe's Authenticode signer instead of the designated requirement |

## Keep PC Awake

| macOS unit | Windows | Status |
|---|---|---|
| KeepAwake | App/Awake/KeepAwake.cs | full |
| KeepAwakeAssertion | App/Awake/KeepAwakeAssertion.cs, Core/Awake/KeepAwakePolicy.cs | full. `PowerCreateRequest` instead of an IOKit assertion |
| KeepAwakeButton | App/Awake/KeepAwakeButton.cs | full |
| KeepAwakePolicy | Core/Awake/KeepAwakePolicy.cs | full |
| KeepAwakePrefs | Core/Awake/KeepAwakePrefs.cs, Core/Awake/AwakePrefsStore.cs | full |
| KeepAwakeSettingsPage | App/Awake/KeepAwakeSettingsPage.cs | full |
| KeepAwakeStatus | Core/Awake/KeepAwakeStatus.cs | full |
| KeepAwakeStatusView | App/Awake/KeepAwakeStatusView.cs | full |
| KeepAwakeTriggers | Core/Awake/KeepAwakeTriggers.cs, App/Awake/KeepAwakeTriggers.cs | full. "An app running" is a light poll instead of launch notifications |
| KeepAwakeTriggersPage | App/Awake/KeepAwakeTriggersPage.cs | full |
| AppSleepRequests | Core/Awake/AppSleepRequests.cs, App/Awake/AppSleepRequests.cs | partial. Windows names the apps keeping it awake only to an elevated process. Unelevated, the "an app asks" trigger is hidden, and sleep-when-done falls back to "something asks" |
| LidSleep | App/Awake/LidSleep.cs, App/Awake/LidSleepWatcher.cs, Core/Awake/LidSleepPolicy.cs | full. Changes the power plan's lid action; UAC only where a policy forbids that, and only inside a click |
| AwakeLog | Core/Awake/AwakeLog.cs | full |
| InputIdle | Core/Awake/InputIdle.cs, App/Awake/InputIdle.cs | full |
| PresenceNudge | App/Awake/PresenceNudge.cs | full |
| PowerSource | App/Awake/PowerSource.cs | full |
| ScreenLock | App/Awake/ScreenLock.cs | full |
| SystemSleep | App/Awake/SystemSleep.cs | full |
| KeyboardLight | App/Awake/KeyboardLight.cs (no-op) | no equivalent. Windows has no general keyboard-backlight API; the setting is kept and nothing reads it |

## Games

| macOS unit | Windows | Status |
|---|---|---|
| IslandGame | Core/Games/IslandGame.cs, App/Games/IslandGameView.cs, App/Games/GameViews.cs | full |
| BreakGame | Core/Games/BreakGame.cs, Core/Games/BreakGameArt.cs, Core/Games/SplitMix64.cs | full |
| BreakGameView | App/Games/BreakGameView.cs, App/Games/PixelCanvas.cs | full |
| HuntGame | Core/Games/HuntGame.cs, Core/Games/HuntGameArt.cs | full |
| HuntGameView | App/Games/HuntGameView.cs | full |
| Office | Core/Games/Office.cs | full |
| OfficeView | App/Games/OfficeView.cs | full |

## Wiring

| macOS unit | Windows | Status |
|---|---|---|
| HookInstaller | Core/Wiring/HookInstaller.cs, HookInstaller.Agents.cs, HookInstaller.Codex.cs, HookInstaller.Node.cs | full. Every command names `node`, since Windows has no shebang |
| HookWiring | Core/Wiring/HookWiring.cs | full |
| ClaudeModWiring | Core/Wiring/ClaudeModWiring.cs | partial. The wiring is ported, but no `mods` folder ships beside the exe, so the installer logs that the mod is missing and never wires it |
| ConfigBackup | Core/Wiring/ConfigBackup.cs | full |
| Diagnostics | Core/Wiring/Diagnostics.cs | full. No Accessibility row; Windows has nothing to grant |
| PluginInventory | Core/Wiring/PluginInventory.cs | full |
| WiringPrefs | Core/Wiring/WiringPrefs.cs | full |
| main | App/App.xaml.cs, App/Surfaces/SurfaceHub.cs, Core/Usage/RecapWiring.cs | full |

## Platform gaps

Each gap below was checked against the code it names.

- **No tab targeting.** Windows Terminal's `wt focus-tab` takes an index and reports
  nothing. conhost has no tabs. An editor's terminal is inside the editor's window. So
  `TerminalFocusRules.AimableHosts` is empty and the window is as precise as AgentBar
  gets (`Core/Surfaces/Terminals.cs`). This has two effects:
  - Dropping a file on a session copies its path and says Ctrl+V instead of pasting
    (`DropToAgent.Decide`).
  - Keystroke approvals go to the session's window only while that window is in front.
- **Keystrokes stop at elevated windows.** UIPI drops `SendInput` from a normal process
  into an elevated one. An agent in an admin terminal cannot be approved by keystroke
  (`App/Input/KeystrokeApprover.cs`, `WindowsSurfacePlatform.cs`). The presence nudge's
  input is dropped the same way, but the idle clock still resets (`PresenceNudge.cs`).
- **Toasts answer only while AgentBar runs.** Presses arrive through
  `ToastNotification.Activated` and no COM activator is registered. A toast pressed in
  Notification Center after AgentBar quit does nothing: it answers nothing
  (`App/Extras/WindowsToasts.cs`).
- **No keyboard backlight.** Windows has no general backlight API; each laptop vendor
  ships its own driver. The setting is kept and ignored (`App/Awake/KeyboardLight.cs`,
  `Core/Awake/KeepAwakePrefs.cs`).
- **Which app keeps the PC awake needs elevation.** `powercfg /requests` lists the
  requesters only to an elevated process. AgentBar does not ask for elevation to read
  it, so the "an app asks" trigger is hidden and sleep-when-done sees only that
  something asks (`Core/Awake/AppSleepRequests.cs`, `App/Awake/KeepAwakeTriggersPage.cs`).
- **Lid mode may ask for UAC.** Lid mode writes the power plan's lid action, which a
  standard user can usually do. Where a policy forbids it, the watcher starts elevated
  through UAC, and only from a click (`App/Awake/LidSleep.cs`).
- **No QR code on the Phone page.** The BCL has no QR generator and no new package may
  come in, so the subscribe link is text with a copy button (`App/Settings/PhonePage.cs`).
- **Shortcuts are on/off only.** Five fixed chords: Ctrl+Alt+A, Ctrl+Alt+D, Ctrl+Alt+Q,
  Ctrl+Alt+Space and Ctrl+Alt+K. Settings shows them with a switch, no recorder. A chord
  another app holds fails to register (`App/Input/HotKeyCenter.cs`).
- **Copilot's numbers come through `winsqlite3.dll`.** That is the SQLite Windows 10 and
  later ship, with no NuGet package (`Core/Usage/Sqlite.cs`).
- **No H.264 on N editions.** Without the Media Feature Pack, Media Foundation has no
  H.264 encoder. Your Day, Wrapped and Replay then save a GIF and say why
  (`App/Recap/RecapEncoder.cs`, `ReplayExport.cs`, `WrappedExport.cs`).
- **No rounded system face.** Cards drawn with the macOS rounded font use the regular UI
  face (`Core/Recap/Canvas.cs`).
- **No liveness by name.** Hooks check the app's heartbeat in `watcher.json` instead of
  running `pgrep`. They relaunch the app from `app-path` instead of `open -b`
  (`Core/Home/AppHeartbeat.cs`, `scripts/hooks/README.md`).
- **Git must be on PATH.** macOS has an `xcrun` shim; on Windows `git.exe` comes from Git
  for Windows on PATH, or the work diff stays empty (`Core/Recap/WorkDiff.cs`).

Not ported, and not a platform limit, so they can still be done:

- The Claude quota switch, "Use a token…" and the claude.ai sign-in in Settings ▸ Usage
  (`ClaudeQuota`, `ClaudeWeb`).
- The away recap on the pill (`AwayRecap`).
- Clawd's gaze, poke, wave and sparkle (`MascotEyes`, `SessionWindow`, `IslandMascot`).
- The Antigravity transcript and Cowork watchers.
- The Claude Code mod: `scripts/mods/` from macOS is not in this repo or the build.
- The cloud poller (`Scripts/cloud/` on macOS) for Cursor cloud agents, Devin and Codex
  cloud.
- The bundled `agentbar` CLI and the hand-wired bridges (`aider`, `goose`, `cline`,
  `amp`) are copied from macOS as they are. Nothing in them handles Windows yet: the
  bridges' shell walk calls `ps`, which falls back to the direct parent.
