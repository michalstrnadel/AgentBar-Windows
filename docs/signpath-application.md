# SignPath Foundation application: answers

Ready-made answers for the form at <https://signpath.org/apply>. The form's exact fields
may differ; take the matching paragraph. Before sending, two-factor authentication must be
on for the GitHub account.

**Project name**
AgentBar for Windows

**Repository**
https://github.com/michalstrnadel/AgentBar-Windows

**Homepage / download page**
https://github.com/michalstrnadel/AgentBar-Windows (README), releases at
https://github.com/michalstrnadel/AgentBar-Windows/releases

**License**
MIT (OSI-approved). The only third-party package, Hardcodet.NotifyIcon.Wpf 2.0.1, is
MIT too (THIRD_PARTY_NOTICES.md); the rest is the project's own code and the .NET
runtime (MIT).

**Short description**
A Windows tray app and on-screen "island" that shows the live status of AI coding agents
(Claude Code, Codex, Copilot, Cursor, Gemini and others) and lets the user answer their
permission requests. Agents report through small Node.js hook scripts that write JSON
files under %USERPROFILE%\.agentbar; the app watches that folder. No account, no
telemetry.

**What will be signed**
AgentBar.exe (x64 and arm64, a self-contained .NET 8 single-file exe) and the two Inno
Setup installers, AgentBar-Setup-x64.exe and AgentBar-Setup-arm64.exe. Both are built by
GitHub Actions (`.github/workflows/build.yml`) on GitHub-hosted Windows runners from a
release tag; the artifact configurations are in `.signpath/artifact-configurations/`.

**Release status**
Released: v0.1.0, 2026-12-09, with installers and portable zips on the releases page. A
winget package is submitted (microsoft/winget-pkgs#501115).

**Team and roles**
One maintainer, Michal Strnadel (GitHub: michalstrnadel), who is author, reviewer and
approver. Outside contributions arrive as pull requests and are reviewed before merging.
The code signing policy is in the README:
https://github.com/michalstrnadel/AgentBar-Windows#code-signing-policy

**Privacy**
https://github.com/michalstrnadel/AgentBar-Windows/blob/main/docs/privacy.md. The app
checks GitHub Releases for updates; it contacts Anthropic or an ntfy server only when the
user switches those features on.

**System changes**
On first launch the app adds its hook entries to the configs of the AI agents it finds
(e.g. ~/.claude/settings.json). The welcome window names each agent it wired and shows
the exact change; every change is backed up first, and Settings ▸ Agents removes it. The
installer has an uninstaller; the README documents removal for the portable zip.

**Why signing**
Unsigned downloads trigger SmartScreen's "Windows protected your PC", which stops most
users at the first run. The project is free and has no budget for a commercial
certificate.

**Contact email**
(the maintainer's own address)
