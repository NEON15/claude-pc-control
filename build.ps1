# Builds ClaudePcControl.exe (overlay) and pcctl.exe (hook + CLI) into .\bin
# with the .NET Framework 4 compiler that ships with Windows 10/11. No other dependencies.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$fw   = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc  = Join-Path $fw 'csc.exe'
$wpf  = Join-Path $fw 'WPF'
$bin  = Join-Path $root 'bin'
New-Item -ItemType Directory -Force $bin | Out-Null

# A running overlay locks its exe: ask it to quit first.
if (Test-Path (Join-Path $bin 'pcctl.exe')) { & (Join-Path $bin 'pcctl.exe') quit | Out-Null; Start-Sleep -Milliseconds 600 }

$common = @(
  '/nologo', '/optimize+', "/lib:$wpf",
  '/r:PresentationFramework.dll', '/r:PresentationCore.dll', '/r:WindowsBase.dll', '/r:System.Xaml.dll',
  '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll',
  "/win32manifest:$root\src\app.manifest",
  "$root\src\ClaudePcControl.cs"
)
& $csc /target:winexe "/out:$bin\ClaudePcControl.exe" @common
if ($LASTEXITCODE) { throw 'overlay build failed' }
& $csc /target:exe "/out:$bin\pcctl.exe" @common
if ($LASTEXITCODE) { throw 'pcctl build failed' }
Write-Output "built: $bin\ClaudePcControl.exe, $bin\pcctl.exe"
