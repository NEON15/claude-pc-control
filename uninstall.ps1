# Removes what install.ps1 added: the MCP server, the pcctl hooks and the skill.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$claude = Join-Path $env:USERPROFILE '.claude'
$pcctl = Join-Path $root 'bin\pcctl.exe'
if (Test-Path $pcctl) { & $pcctl quit | Out-Null }

if (Get-Command claude -ErrorAction SilentlyContinue) { $ErrorActionPreference = 'Continue'; claude mcp remove ghost-cursor --scope user 2>&1 | Out-Null; $ErrorActionPreference = 'Stop' }

$settingsPath = Join-Path $claude 'settings.json'
if (Test-Path $settingsPath) {
  $settings = Get-Content $settingsPath -Raw | ConvertFrom-Json
  if ($settings.PSObject.Properties['hooks']) {
    foreach ($prop in @($settings.hooks.PSObject.Properties)) {
      $kept = @($prop.Value | Where-Object { ($_ | ConvertTo-Json -Depth 10) -notmatch 'pcctl\.exe' })
      if ($kept.Count -eq 0) { $settings.hooks.PSObject.Properties.Remove($prop.Name) } else { $settings.hooks.($prop.Name) = $kept }
    }
    $settings | ConvertTo-Json -Depth 20 | Set-Content $settingsPath -Encoding UTF8
  }
}
Remove-Item (Join-Path $claude 'skills\claude-pc-control') -Recurse -Force -ErrorAction SilentlyContinue
Write-Output 'Removed. State files remain in ~\.claude\pc-control (delete by hand if you like).'
