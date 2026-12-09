# Microsoft Store

The Store build is the same app in an MSIX package (`installer/msix/`). The Store signs
it, so it starts without a SmartScreen warning, and the Store installs its updates.
Ratings and reviews come with the listing.

## What differs in the Store build

`src/AgentBar/Stores/StorePackage.cs` notices the package at run time; the rest of the
app is identical.

- **Updates**: the Store's. AgentBar never checks GitHub. **Check for Updates…** opens
  the Store's Downloads and updates page, and Settings ▸ General says "Updates come from
  the Microsoft Store." instead of offering the automatic-install switch.
- **Start at sign-in**: the manifest's `StartupTask` (off until switched on in
  Settings ▸ General; Settings ▸ Apps ▸ Startup shows it too), not the Run key.
- **`agentbar://` links**: declared in the manifest, not written to the registry.
- **Hooks relaunch it** through the execution alias `agentbar.exe` in
  `%LOCALAPPDATA%\Microsoft\WindowsApps`. The package folder changes with every version
  and cannot be started from outside.
- **Notifications** use the package's identity instead of a registry registration.

Its data is the same `%USERPROFILE%\.agentbar`, so moving between the Store build and
the installer keeps settings, rules and history. Run one or the other, not both.

Tested in the Windows 11 ARM64 VM by registering the package folder
(`pack.ps1 -LayoutOnly`, then `Add-AppxPackage -Register`): the `app-path` file names
the alias, a hook-style `agentbar.exe --background` start works, `agentbar://settings`
opens Settings with no other registration present, the Start at sign-in switch turns
the startup task on (state 2), and the Settings note appears.

## One-time setup (the owner)

1. **Developer account.** Sign up at <https://storedeveloper.microsoft.com> as an
   individual. Free for individuals. It asks for a Microsoft account and an identity check.
2. **Reserve the name.** Partner Center ▸ Apps and games ▸ New product ▸ MSIX or PWA
   app ▸ name `AgentBar`.
3. **Copy the identity.** The app ▸ Product management ▸ Product identity has three
   values. Put them in GitHub ▸ Settings ▸ Secrets and variables ▸ Actions ▸
   **Variables**:

   | Variable | Partner Center field | Looks like |
   |---|---|---|
   | `MSIX_IDENTITY_NAME` | Package/Identity/Name | `MichalStrnadel.AgentBar` |
   | `MSIX_PUBLISHER` | Package/Identity/Publisher | `CN=XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX` |
   | `MSIX_PUBLISHER_DISPLAY_NAME` | Package/Properties/PublisherDisplayName | `Michal_Strnadel` |

## Each submission

1. Run the **build** workflow (Actions ▸ build ▸ Run workflow, or push a `v*` tag).
2. Download the run's **AgentBar-store** artifact; inside is `AgentBar.msixbundle` (x64
   and arm64).
3. Partner Center ▸ the app ▸ a new submission ▸ **Packages**: upload the bundle.
4. Fill in the rest from the listing below, then submit. Certification usually takes one
   to three working days.

A later version: bump `<Version>` in `src/AgentBar/AgentBar.csproj` (the package
version is that plus `.0`), build, and upload the new bundle to a new submission.
The bundle itself carries the build time as its version (`2026.1209.1722.0`); the Store
compares that, so keep `pack.ps1` from passing `/bv`.

## Listing

**Category**: Developer tools. **Pricing**: Free. **Markets**: all.

**Privacy policy URL**:
<https://github.com/michalstrnadel/AgentBar-Windows/blob/main/docs/privacy.md>

**Website**: <https://github.com/michalstrnadel/AgentBar-Windows>
**Support**: <https://github.com/michalstrnadel/AgentBar-Windows/issues>

**Short description**:

> Live status and approvals for your AI coding agents: Claude Code, Codex, Copilot,
> Cursor, Gemini and more, in the tray and an island at the top of the screen.

**Description**:

> AgentBar shows what your AI coding agents are doing, without switching windows. Every
> Claude Code, Codex, Copilot, Cursor, Gemini, Qwen Code, OpenCode, Antigravity and
> Devin session gets a row: working, waiting on you, done or failed.
>
> When an agent asks for permission, the tray icon turns amber and the island at the top
> of the screen shows the request, the command and how far it reaches. Allow or deny it
> right there. If AgentBar is not running, the agent's own prompt appears as before.
>
> • Two surfaces, your pick: a tray icon, an island, or both.
> • Rules you write may answer for you, and every answer, yours or a rule's, goes into a
>   sealed decision record you can verify.
> • Usage and cost per agent, Your Day recap, Replay of a turn.
> • Keep PC Awake while agents work, with a countdown.
> • Everything stays on your PC: no account, no telemetry.
>
> Free and open source (MIT).

**What's new in this version**: the release's CHANGELOG entry, shortened.

**Features** (up to 20, one line each):

- Live status of every AI coding agent session
- Approve or deny permission requests from the tray or the island
- Rules you write can answer for you, with a sealed record of every decision
- Usage and cost per agent
- Keep PC Awake while agents work
- No account, no telemetry

**Search terms** (up to 7): `claude code`, `codex`, `ai agents`, `copilot`,
`coding agent`, `developer tools`, `tray`

**Screenshots** (at least one, 1366×768 or larger, PNG): the README's media in
`docs/assets/media/` are crops smaller than that (the largest is 1120×920), so place
them centred on a 1920×1080 light-grey canvas: `tray-menu.png`, the middle frame of
`island-approval.gif`, the first frame of `settings-tour.gif`.

**Logos**: the package carries its own (`installer/msix/Assets`). The Store listing
also wants a 300×300 Store logo; use `docs/assets/app-icon.png` scaled up, or a new
300×300 export.

## Certification notes

**Restricted capability `runFullTrust`**: Partner Center asks why. Answer:

> AgentBar is a desktop app (WPF, .NET 8) packaged with the Desktop Bridge. It reads
> the status files its hook scripts write under %USERPROFILE%\.agentbar, starts the
> user's terminal to bring an agent session forward, and shows a tray icon. These need
> a full-trust desktop process.

**Notes for certification**:

> AgentBar runs in the notification area (tray), not as a window. After launch, find
> its icon in the tray overflow (^) and click it. Settings opens from the icon's menu.
> It needs an AI coding agent such as Claude Code to show sessions; without one, the
> "Try an approval" button in the welcome window (shown on first launch) raises a
> sample request to answer.
