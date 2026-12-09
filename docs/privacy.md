# Privacy policy

AgentBar for Windows, every build: the installer, the portable zip, winget and the
Microsoft Store. Last changed 2026-12-09.

## The short version

AgentBar has no account, no telemetry, no analytics and no ads. It does not send your
code, your prompts or your agents' output anywhere. What it knows about your sessions
stays in `%USERPROFILE%\.agentbar` on your PC.

## What stays on your PC

- The state of each agent session (what the agents' hooks write), the requests waiting
  for an answer, and your answers.
- The decision record (`decisions.jsonl`), the rules you wrote, history, settings.
- Tokens you paste in (a Claude token, a phone relay token), encrypted with Windows
  DPAPI so only your Windows account can read them.

Delete the folder and all of it is gone. The README's Uninstall section explains how.

## What goes over the network, and when

Only these, and nothing else:

1. **Update check: GitHub.** The installer and zip builds ask GitHub's public releases
   API for the newest AgentBar release every four hours and after the PC wakes, and
   download it when there is one. GitHub sees the request like any web request (your IP
   address and the user agent `AgentBar-Windows`). Nothing about you or your
   sessions is sent. The Microsoft Store build makes no such request: the Store updates
   it.
2. **Claude usage: Anthropic. Off until you switch it on.** With Settings ▸ Usage ▸ **Ask
   Anthropic for Claude's usage** on, AgentBar asks api.anthropic.com for your plan's usage with your own
   Claude credentials, the same request Claude Code makes.
3. **Approvals on your phone: ntfy. Off until you switch it on.** With Settings ▸ Phone
   on, a request that waits on you is sent to the ntfy server you chose (ntfy.sh by
   default) under a topic only your devices know, and your answer comes back the same
   way. The request's text goes with it; that is what you read on the phone.
4. **Links you click.** "Send Feedback…", "What's New" and similar rows open a page in
   your browser. Nothing is sent unless you send it there.

## Third parties

GitHub (update check), Anthropic (usage, if switched on) and the ntfy server (phone, if
switched on) handle the requests above under their own privacy policies. AgentBar shares
nothing with anyone else and sells nothing.

## Contact

Questions or concerns: open an issue at
<https://github.com/michalstrnadel/AgentBar-Windows/issues>.
