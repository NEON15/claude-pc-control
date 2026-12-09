# Claude PC Control

Two things for letting Claude (Claude Code / Claude desktop app) operate a Windows PC without surprising you:

1. **Control overlay.** While Claude is controlling the PC you see an orange vignette on the active monitor, an outline and tag on the window it is acting in, a cursor halo with click ripples, and a status pill with a **Stop** button (also **Ctrl+Alt+Backspace**). Stop blocks further control calls through a `PreToolUse` hook until you send your next message or click Resume. The overlay is excluded from screen capture, so Claude cannot see or click it.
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

## Limits and safety
- Browsers are read-only, terminals/IDEs are click and scroll only, no typing. Refused: Claude's own window, UAC and credential prompts, Task Manager, Registry Editor, lock screen, password fields. Ctrl/Alt/Win shortcuts are not sent.
- Windows running as administrator reject posted input. Games / DirectX, drag-and-drop and menus that need real focus are unreliable.
- The ghost screenshot shows everything on that monitor (no masking of unapproved apps): keep private windows off the ghost monitor.
- Status: personal project, tested on Windows 10 with two monitors (ghost click + type into Notepad with the real cursor unmoved). Scroll, Electron apps (UIA path), and the hotkey/Stop button pressed by hand are less tested. Use at your own risk; it controls your PC.

## Layout
`src/` C# sources (`ClaudePcControl.cs` overlay + pcctl, `GhostMcp.cs` MCP server, `Win.cs` window helpers, `app.manifest` per-monitor DPI) - `build.ps1` - `install.ps1` / `uninstall.ps1` - `skill/SKILL.md` (usage, rules, settings, troubleshooting) - `experiments/` input-injection feasibility test.

State and config live in `%USERPROFILE%\.claude\pc-control\` (`config.txt`: `capture=0|1`, `timeout=120`).

## License
MIT
