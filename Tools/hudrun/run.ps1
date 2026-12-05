# Plays a HUD script (issue #619) in the built player and prints its report.
#
#   Tools\hudrun\run.ps1 <script.txt> [output folder] [player.exe]
#
# The player opens on the new-game page (generated map) in a 1600 x 900
# window; the script, its report, screenshots and the player log go to the
# output folder (default Logs\hudrun). Exit code: the player's (0 when every
# step was ok, 1 when some were not, 2 when the script could not be read).
param(
    [Parameter(Mandatory = $true, Position = 0)][string]$Script,
    [Parameter(Position = 1)][string]$Out,
    [Parameter(Position = 2)][string]$Player
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
if (-not $Out) { $Out = Join-Path $root 'Logs\hudrun' }
if (-not $Player) { $Player = Join-Path $root 'Build\StandaloneWindows64\OpenSquare.exe' }
New-Item -ItemType Directory -Force -Path $Out | Out-Null
$Out = (Resolve-Path $Out).Path
$name = [IO.Path]::GetFileName($Script)
Copy-Item (Resolve-Path $Script).Path (Join-Path $Out $name) -Force
$report = Join-Path $Out ([IO.Path]::ChangeExtension($name, '.report.txt'))
Remove-Item $report -ErrorAction SilentlyContinue

# Relative files in the script (shot, dump) land in the output folder.
$p = Start-Process -FilePath $Player -WorkingDirectory $Out -PassThru -ArgumentList @(
    '-screen-fullscreen', '0', '-screen-width', '1600', '-screen-height', '900',
    '-logFile', (Join-Path $Out 'player.log'),
    '-osuipage', 'new', '-osuitab', 'generated',
    '-osuiscript', (Join-Path $Out $name))
if (-not $p.WaitForExit(1800000)) { $p.Kill(); Write-Host 'Timed out after 30 minutes.' }
if (Test-Path $report) { Get-Content $report } else { Write-Host "No report: see $(Join-Path $Out 'player.log')" }
exit $p.ExitCode
