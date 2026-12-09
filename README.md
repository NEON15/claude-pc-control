# Claude PC Control

Two things for letting Claude (Claude Code / Claude desktop app) operate a Windows PC without surprising you:

1. **Control overlay.** While Claude is controlling the PC you see an orange vignette on the active monitor, an outline and tag on the window it is acting in, a cursor halo with click ripples, and a status pill with a **Stop** button (also **Ctrl+Alt+Backspace**). Stop blocks further control calls until you send your next message or click Resume (see the safety gate below). The overlay is excluded from screen capture, so Claude cannot see or click it.
2. **Ghost cursor.** An MCP server (`ghost-cursor`) giving Claude a second cursor: `screenshot`, `click`, `move`, `type`, `key`, `scroll`, `monitors`. It posts input to the window under the point (or presses controls through UI Automation) on a monitor of its own, so your real mouse and keyboard focus are not touched. In the overlay an orange arrow tagged "Claude" glides to each action.

The included skill tells Claude to use the ghost cursor by default, and to ask before falling back to computer use (which does move your real mouse).

## Requirements
- Windows 10 / 11. Nothing to install: the exes build with the .NET Framework 4 `csc.exe` that ships with Windows.
- [Claude Code](https://claude.com/claude-code) CLI on PATH (for registering the MCP server).

## Install
```powershell
git clone <this repo> ; cd claude-pc-control
powershell -ExecutionPolicy Bypass -File install.ps1
```
This builds `bin\ClaudePcControl.exe` (overlay), `bin\pcctl.exe` (hooks + CLI), `bin\ghostmcp.exe` (MCP server); registers `ghost-cursor` user-wide; adds the hooks to `~/.claude/settings.json` (first run saves `settings.json.bak-pc-control`); and copies the skill to `~/.claude/skills/claude-pc-control`. **Restart the Claude app** afterwards.

Check it: `bin\pcctl.exe on test` (overlay appears), `bin\pcctl.exe off`. `claude mcp list` should show `ghost-cursor` connected.

Remove: `powershell -File uninstall.ps1`.

## Safety gate (v0.2.0)
One check guards every action. Claude Code's `PreToolUse` hook (`pcctl hook pre`) runs it, and so does `ghostmcp.exe` itself before every tool except `monitors`.
- **Stop works for every agent.** The ghost-cursor server checks the Stop state itself, so Codex, Gemini or any other client that launches `ghostmcp.exe` is blocked too, not only Claude Code. The server also starts the overlay for each action, so those agents show the vignette and the Stop button as well. If the overlay exe is missing, the server refuses to act.
- **Fails closed.** If the check itself errors (state folder unreadable, file write fails), the action is blocked. Only the overlay-only hook events (post, stop, prompt) fail open.
- **Run time limit.** `max_run` (default 600 s) caps continuous control. After that the gate pauses itself (`pcctl status` shows `paused: yes (time)`) and blocks every action until you send a new message or click Resume. A gap longer than `timeout` (default 120 s) ends a run. `max_run=0` turns the limit off.
- **App allowlist (optional).** `allow_apps=spotify,notepad` in `config.txt` limits the ghost cursor to those processes. Ghost screenshots hatch out everything else: other windows, and the desktop and taskbar unless `explorer` is listed. Actions in other apps are refused. Unset means every app (the old behaviour). Computer use has its own allowlist in the Claude app; this setting does not change it.

## What it does not protect against
- An agent that ignores tool errors and calls Windows APIs directly through a shell. The gate guards these tools, not the machine.
- Computer use (`mcp__computer-use__*`) is guarded only through the Claude Code hook. That tool runs inside the Claude app, not in this server.
- Without `allow_apps`, ghost screenshots see the whole monitor. Keep private windows off the ghost monitor, or set the allowlist.
- No telemetry or network code. The exes only read the screen, post input, and write state files under `%USERPROFILE%\.claude\pc-control\`.

## Limits
- Browsers are read-only, terminals/IDEs are click and scroll only, no typing. Refused: Claude's own window, UAC and credential prompts, Task Manager, Registry Editor, lock screen, password fields. Ctrl/Alt/Win shortcuts are not sent.
- Windows running as administrator reject posted input. Games / DirectX, drag-and-drop and menus that need real focus are unreliable.
- Status: personal project, tested on Windows 10 Pro with two monitors. v0.2.0 gate tested by driving `ghostmcp.exe` over stdio with no hooks: Stop, time limit, fail-closed and allowlist masking. Untested: Windows 11 (including Home) and clients other than Claude Code. Use at your own risk; it controls your PC.

## Layout
`src/` C# sources (`ClaudePcControl.cs` overlay + pcctl, `GhostMcp.cs` MCP server, `Win.cs` window helpers, `app.manifest` per-monitor DPI) - `build.ps1` - `install.ps1` / `uninstall.ps1` - `skill/SKILL.md` (usage, rules, settings, troubleshooting) - `experiments/` input-injection feasibility test.

State and config live in `%USERPROFILE%\.claude\pc-control\` (`config.txt`: `capture=0|1`, `timeout=120`, `max_run=600`, `allow_apps=`).

## License
MIT
