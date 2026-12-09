---
name: claude-pc-control
description: "How Claude controls a Windows PC: ghost cursor (mcp__ghost-cursor__*) by default, computer use only when the user says so, plus the orange control overlay (vignette, status pill, Stop button, Ctrl+Alt+Backspace). Use before any desktop-app or mouse/keyboard task, or to toggle, test or debug the overlay."
---

# Claude PC & Mouse Cursor Control

## Ghost cursor first (default)
For any task in the PC's desktop apps, use the **ghost cursor** tools, not computer use, unless the user says to use computer use or the real mouse. The ghost cursor is a second cursor for Claude: it acts on its own monitor (default: one the user's cursor is not on, secondary first) while the user keeps their mouse and keyboard.

| Tool (`mcp__ghost-cursor__`) | Use |
|---|---|
| `monitors` | which monitor is the user's, which is the ghost's |
| `screenshot` (`monitor`=N switches the ghost monitor) | look first; x,y for every other tool are in this frame (long side 1280) |
| `click` (x, y, button, clicks, method) | posts the click to the window under the point, or presses it through UI Automation (Electron/WPF/UWP) |
| `move` | hover |
| `type` (text, optional x,y, `replace`) | types into the window under the ghost cursor: click the field first |
| `key` | one key (enter, tab, esc, arrows, f1-f12...), no combos |
| `scroll` | wheel at x,y |

Working loop: `screenshot` -> one action -> `screenshot` to check. Posted input is fire-and-forget: the tool says "sent", only a screenshot proves it worked.

Built-in limits (same tiers as computer use):
- Browsers (chrome, msedge, opera, firefox...) are read-only: use the Claude in Chrome tools for web pages.
- Terminals and IDEs: click and scroll only, no typing: use the shell tools.
- Refused outright: Claude's own window, UAC / credential prompts, Task Manager, Registry Editor, lock screen, password fields.
- Windows running as administrator reject posted input.
- Unreliable: games / DirectX, drag-and-drop, Ctrl/Alt/Win shortcuts, menus that need real focus, some Electron page content.

When the ghost cursor cannot do a step (refused, or two tries with no visible effect): say what failed and **ask the user** before switching to computer use, because computer use moves their real mouse. If the user said to use the real mouse or computer use, use computer use for that task.
If the ghost monitor is the one the user is working on (`monitors` says so) and another monitor exists, use the other one unless the user asked otherwise. Privacy: the ghost screenshot sees everything on that monitor (no masking of unapproved apps, unlike computer use): do not read or act on unrelated private content there.

## What it does
A small Windows overlay (`ClaudePcControl.exe`) is driven by Claude Code hooks, so it works for every computer-use action with no manual step:

| Hook (in `~/.claude/settings.json`) | Command | Effect |
|---|---|---|
| PreToolUse `mcp__computer-use__.*\|mcp__remote-devices__computer.*\|mcp__ghost-cursor__.*` | `pcctl.exe hook pre` | overlay goes LIVE (starts it if needed); **blocks the call with exit 2 if the user pressed Stop** |
| PostToolUse / PostToolUseFailure, same matcher | `pcctl.exe hook post` | heartbeat |
| Stop, SessionEnd | `pcctl.exe hook stop` | overlay fades out at the end of the turn |
| UserPromptSubmit | `pcctl.exe hook prompt` | a new user message clears Stop |

On screen while live:
- **Orange vignette + 4 px border** on the monitor that holds the mouse cursor, breathing slowly.
- **Orange outline + tag** ("Claude - notepad") on the foreground window, i.e. the app being acted in. Claude's own window, desktop and taskbar are skipped.
- **Cursor halo** that follows the mouse; ripple on each click / type / key action (not on screenshots).
- **Ghost mode** (ghost-cursor tools): an orange arrow cursor tagged "Claude" glides to each ghost action; the vignette, pill ("Claude's ghost cursor is working here") and window outline follow the ghost cursor's monitor and the window under it, not the user's mouse.
- **Status pill** top-centre: "Claude is controlling your PC" or "Claude is watching your screen" (screenshot, zoom, wait...), the last action and its age, and **Stop** (Ctrl+Alt+Backspace). Clicking it never steals focus.
- **Tray icon** (orange dot): Stop/Resume, "Show test overlay (5 s)", Quit.

All overlay windows are excluded from screen capture (`WDA_EXCLUDEFROMCAPTURE`), so Claude's own screenshots stay clean and it cannot see or click the Stop button.

## Rules for Claude during computer use
1. Nothing to start: the PreToolUse hook shows the overlay. Do not run `pcctl on` before computer use.
2. If a computer-use or ghost-cursor call fails with "The user took back control of the PC...", "control has run for longer than the time limit" or "its safety check failed", **stop all computer-use and ghost-cursor actions this turn**. Say what you were about to do and ask how to continue. Never run `pcctl resume` yourself, never delete the `paused` or `run.txt` files, never change `max_run` or `allow_apps`, and never edit the hooks to get around it: Stop is the user's kill switch. It unlocks when the user sends a new message or clicks Resume.
3. Do not press Ctrl+Alt+Backspace or click the tray icon yourself.

## Files
- Code: `<install dir>\` - `src\ClaudePcControl.cs` (overlay + pcctl), `src\GhostMcp.cs` (ghost-cursor MCP server, stdio JSON-RPC), `src\Win.cs` (window-under-point helpers), `src\app.manifest` (per-monitor DPI), `build.ps1`, `bin\ClaudePcControl.exe` (overlay), `bin\pcctl.exe` (hook + CLI), `bin\ghostmcp.exe` (MCP, registered user-wide as `ghost-cursor` in `~/.claude.json`).
- Ghost position: `%USERPROFILE%\.claude\pc-control\ghost.txt` (monitor device, x, y in physical pixels).
- State: `%USERPROFILE%\.claude\pc-control\` - `state.txt`, `paused`, `config.txt`, `overlay.log` (crashes). Kept outside AppData on purpose: Claude's shell is an MSIX container that redirects AppData, and the overlay is started via `explorer.exe` outside it.

## Commands (`<install dir>\bin\pcctl.exe`)
| Command | Does |
|---|---|
| `pcctl status` | overlay running?, active, last tool, paused |
| `pcctl on [label]` / `pcctl off` | manual show / hide (testing) |
| `pcctl pause` / `pcctl resume` | same as Stop / Resume (resume only when the user asks) |
| `pcctl quit` | close the overlay (the next computer-use call restarts it) |

## Settings (`%USERPROFILE%\.claude\pc-control\config.txt`, read at overlay start; `pcctl quit` to apply)
- `capture=0` (default) hides the overlay from screenshots. `capture=1` makes it visible to screenshots, for testing or screen-recording a demo.
- `timeout=120` failsafe: hide when no computer-use call for this many seconds even if the Stop hook never ran. A gap this long also ends a run for `max_run`.
- `max_run=600` (read on every action): continuous control longer than this many seconds pauses itself (`paused: yes (time)`) until the user sends a message or clicks Resume. `0` = no limit.
- `allow_apps=` (read on every action, empty = all): comma-separated process names, e.g. `spotify,notepad,explorer`. Ghost screenshots hatch out everything else, and ghost actions in other apps are refused. Does not affect computer use.

## Safety gate (v0.2.0)
One check (`Gate.Check` in `ClaudePcControl.cs`) runs in the `pcctl hook pre` hook and inside `ghostmcp.exe` before every tool except `monitors`, so Stop, `max_run` and `allow_apps` hold for any agent that launches the server (Codex, Gemini...), not only Claude Code. It fails closed: an error while checking blocks the action. `ghostmcp.exe` also starts the overlay for each action, and refuses to act if the overlay exe is missing.

## Test it
```
pcctl.exe on left_click     # overlay appears; move the mouse, focus another window
pcctl.exe off
```
To see it in a screenshot, set `capture=1`, `pcctl quit`, `pcctl on`, then capture with PowerShell `CopyFromScreen` (computer-use screenshots mask apps that are not on the allowlist).

## Change or rebuild
Edit `src\ClaudePcControl.cs` (C# 5 only: no `$""`, no `?.`), then run `build.ps1`; it quits the running overlay first. Colours: `Orange` / `Ink` at the top of `class Overlay`. Vignette depth: `const double S = 140` in `BuildVignette`. Hotkey: `RegisterHotKey` in `BuildPill`.

## Troubleshooting
- Overlay never appears: `pcctl status`; check the hooks exist in `~/.claude/settings.json` (search `pcctl.exe`); hooks load at session start, so restart the Claude app after first install.
- Appears on the wrong monitor: it follows the mouse cursor's monitor by design.
- Stuck on: `pcctl off`, or wait for `timeout`.
- Crash: read `overlay.log`.
- Ghost click did nothing: retry with `method: "uia"` or `"message"`; some apps only take real input (then ask the user about computer use).
- Ghost tools missing: `claude mcp list` should show `ghost-cursor ... Connected`; restart the Claude app after install.
- Remove: `claude mcp remove ghost-cursor --scope user`; delete the six `pcctl.exe` hook entries from `~/.claude/settings.json` (or run `uninstall.ps1`; backup from install: `settings.json.bak-pc-control`), then `pcctl quit`.
