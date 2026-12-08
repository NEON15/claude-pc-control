# claude-pc-control

Live overlay shown while Claude controls this PC through computer use: an orange vignette on the active monitor, an outline on the window being acted in, a cursor halo with click ripples, and a status pill with a Stop button (Ctrl+Alt+Backspace) that blocks further computer-use calls through a PreToolUse hook.

- Build: `powershell -File build.ps1` (uses the .NET Framework 4 `csc.exe` that ships with Windows; no other dependencies).
- Hooks and usage: see the `claude-pc-control` skill (`~/.claude/skills/claude-pc-control/SKILL.md`).
- State and config: `%USERPROFILE%\.claude\pc-control\`.
