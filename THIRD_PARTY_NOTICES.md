# Third-Party Notices

## Bundled component

AgentBar for Windows bundles one third-party package:

### Hardcodet.NotifyIcon.Wpf

- Notification-area (system tray) icon support for WPF.
- License: MIT (version 2.0.1, as its NuGet package declares).
- https://github.com/hardcodet/wpf-notifyicon

## Marks of the tools AgentBar shows

AgentBar identifies third-party AI coding tools in its tray icon and its island panel.
The pictures are the macOS app's, extracted by `scripts/extract-art.js` into
`src/AgentBar/Resources/art/` and embedded in the exe. The marks and names below are used
nominatively — to indicate which tool a session belongs to — and remain the property of
their respective owners.

- **OpenAI logo** (shown for Codex sessions; `art/mark/codexLogo_*`,
  `art/mark/codexMascotMark_*`, `art/mascot/codex_*`) — trademark of OpenAI. Vector
  sourced from the public simple-icons collection (icons released under CC0; the
  trademark itself is not). The animated Codex mark pairs it with a generic braille
  dot-matrix (not a trademark).
- **GitHub Copilot pixel-art mascot head** (`art/mark/copilotMascotMark_*`,
  `art/mascot/copilot_*`) — trademark of GitHub, Inc. The animated Copilot mark is a
  faithful pixel-by-pixel reproduction of GitHub's official pixel-art Copilot mascot.
- **Google Antigravity logo** (`art/mascot/antigravity_*`) — trademark of Google LLC.
  The animated Antigravity mark is a faithful pixel-by-pixel reproduction of the
  official pixel rainbow arch.
- **Cursor logo** (`art/mark/cursorLogo_*`) — trademark of Anysphere Inc. Shown for
  Cursor CLI sessions as the official cube app icon (sourced from cursor.com), used
  nominatively to identify the tool.
- **Google Gemini CLI logo** (`art/mark/geminiLogo_*`) — trademark of Google LLC. Shown
  for Gemini CLI sessions as the official gradient "&gt;" app icon (sourced from
  geminicli.com), used nominatively to identify the tool.
- **Clawd crab sprite** (shown for Claude sessions; `art/mascot/claude_*`,
  `art/clawd-scene/`) — pixel-art frames derived from `Clawd-CrabWalking.gif`; Clawd is
  the community mascot of Anthropic's Claude. The laptop and thinking poses in
  `src/AgentBar.Core/Mascot/ClawdSceneArt.cs` are adapted from scoobynko/claude-code-mods,
  MIT License, Copyright (c) 2026 scoobynko; that license's permission notice applies
  to them.
- **Qwen name** (shown for Qwen Code sessions; `art/mark/qwenMark_*`) — "Qwen" is a
  trademark of Alibaba Group. The Q-ring mark AgentBar shows is original artwork drawn
  for this project, not Alibaba's logo; the name is used nominatively to identify the
  tool.
- **OpenCode name** (shown for OpenCode sessions; `art/mark/opencodeMark_*`) — OpenCode
  is an open-source project; its name remains with its maintainers. The
  terminal-chevron mark AgentBar shows is original artwork drawn for this project; the
  name is used nominatively to identify the tool.
- **Devin name** (shown for Devin cloud sessions; `art/mark/devinMark_*`) — "Devin" is a
  trademark of Cognition AI, Inc. The heavy-D letterform mark AgentBar shows is
  original artwork drawn for this project, not Cognition's logo; the name is used
  nominatively to identify the tool.

AgentBar is an independent project and is not affiliated with, endorsed by, or
sponsored by Anthropic, OpenAI, GitHub, Google, Anysphere, Alibaba, Cognition,
Microsoft, or the OpenCode maintainers.
