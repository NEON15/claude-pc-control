# Installs Claude PC Control for the current user:
#   1. builds the exes (build.ps1)
#   2. registers the ghost-cursor MCP server (needs the `claude` CLI on PATH)
#   3. adds the overlay hooks to ~/.claude/settings.json (backup: settings.json.bak-pc-control)
#   4. copies the skill to ~/.claude/skills/claude-pc-control
# Safe to run twice. Restart the Claude app afterwards (hooks and MCP load at session start).
$ErrorActionPreference = 'Stop'
$root   = $PSScriptRoot
$claude = Join-Path $env:USERPROFILE '.claude'
$exeDir = (Join-Path $root 'bin') -replace '\\', '/'

& (Join-Path $root 'build.ps1')

# 2. MCP server
if (Get-Command claude -ErrorAction SilentlyContinue) {
  $ErrorActionPreference = 'Continue'   # PS 5.1 turns native stderr into errors
  claude mcp remove ghost-cursor --scope user 2>&1 | Out-Null
  claude mcp add ghost-cursor --scope user -- "$exeDir/ghostmcp.exe" 2>&1 | Out-Null
  $ErrorActionPreference = 'Stop'
} else {
  Write-Warning "claude CLI not found. Register by hand: claude mcp add ghost-cursor --scope user -- `"$exeDir/ghostmcp.exe`""
}

# 3. hooks
$settingsPath = Join-Path $claude 'settings.json'
if (-not (Test-Path $claude)) { New-Item -ItemType Directory -Force $claude | Out-Null }
$settings = if (Test-Path $settingsPath) { Get-Content $settingsPath -Raw | ConvertFrom-Json } else { New-Object psobject }
if ((Test-Path $settingsPath) -and -not (Test-Path "$settingsPath.bak-pc-control")) {
  Copy-Item $settingsPath "$settingsPath.bak-pc-control"
}
if (-not $settings.PSObject.Properties['hooks']) { $settings | Add-Member hooks (New-Object psobject) }
$matcher = 'mcp__computer-use__.*|mcp__remote-devices__computer.*|mcp__ghost-cursor__.*'
$plan = @(
  @('PreToolUse', $matcher, 'pre'), @('PostToolUse', $matcher, 'post'), @('PostToolUseFailure', $matcher, 'post'),
  @('UserPromptSubmit', $null, 'prompt'), @('Stop', $null, 'stop'), @('SessionEnd', $null, 'stop')
)
foreach ($p in $plan) {
  $event = $p[0]; $cmd = "`"$exeDir/pcctl.exe`" hook $($p[2])"
  $entry = [ordered]@{ hooks = @([ordered]@{ type = 'command'; command = $cmd; timeout = 5 }) }
  if ($p[1]) { $entry = [ordered]@{ matcher = $p[1]; hooks = $entry.hooks } }
  $existing = @()
  if ($settings.hooks.PSObject.Properties[$event]) { $existing = @($settings.hooks.$event) }
  # drop older pcctl entries (e.g. from a moved install), keep everyone else's
  $existing = @($existing | Where-Object { ($_ | ConvertTo-Json -Depth 10) -notmatch 'pcctl\.exe' })
  $new = @($existing) + (New-Object psobject -Property $entry)
  if ($settings.hooks.PSObject.Properties[$event]) { $settings.hooks.$event = $new } else { $settings.hooks | Add-Member $event $new }
}
$settings | ConvertTo-Json -Depth 20 | Set-Content $settingsPath -Encoding UTF8

# 4. skill
$skillDir = Join-Path $claude 'skills\claude-pc-control'
New-Item -ItemType Directory -Force $skillDir | Out-Null
(Get-Content (Join-Path $root 'skill\SKILL.md') -Raw).Replace('<install dir>', $root) |
  Set-Content (Join-Path $skillDir 'SKILL.md') -Encoding UTF8

Write-Output "Installed. Restart the Claude app, then run: $root\bin\pcctl.exe on test  (and pcctl.exe off)"
