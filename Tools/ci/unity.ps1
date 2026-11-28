# Runs Unity in batch mode for CI and local checks. Windows (PowerShell 5.1
# or 7); on Linux and macOS use unity.sh, which takes the same commands.
#
#   Tools\ci\unity.ps1 test-editmode [results.xml]
#   Tools\ci\unity.ps1 build <linux|windows|macos> [output path]
#   Tools\ci\unity.ps1 asset-editor <linux|windows|macos> [output path]
#
# "build" makes the game's player (Build\<target>\), "asset-editor" the
# asset editor's (Build\AssetEditor<target>\, docs\ASSETS.md "Builds").
#
# Finds the editor version in ProjectSettings\ProjectVersion.txt under the
# default Unity Hub folder, or uses $env:UNITY_EDITOR if set. The machine must
# already have an activated Unity license (docs\CI.md, "Unity licensing").
# This script never takes or prints license credentials.
param(
    [Parameter(Position = 0)][string]$Command,
    [Parameter(Position = 1)][string]$Arg1,
    [Parameter(Position = 2)][string]$Arg2
)
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
Set-Location $root

function Show-Usage {
    Write-Host 'Tools\ci\unity.ps1 test-editmode [results.xml]'
    Write-Host 'Tools\ci\unity.ps1 build <linux|windows|macos> [output path]'
    Write-Host 'Tools\ci\unity.ps1 asset-editor <linux|windows|macos> [output path]'
    exit 64
}

$version = ((Get-Content 'ProjectSettings\ProjectVersion.txt' | Where-Object { $_ -like 'm_EditorVersion:*' }) -replace '^m_EditorVersion:\s*', '').Trim()
$editor = $env:UNITY_EDITOR
if (-not $editor) { $editor = "C:\Program Files\Unity\Hub\Editor\$version\Editor\Unity.exe" }
if (-not (Test-Path $editor)) {
    Write-Error "Unity $version not found at $editor. Install it from Unity Hub or set UNITY_EDITOR."
    exit 69
}

New-Item -ItemType Directory -Force -Path 'Logs' | Out-Null

function Invoke-Unity([string]$log, [string[]]$unityArgs) {
    Write-Host "Unity ${version}: $($unityArgs -join ' ')"
    $all = @('-batchmode', '-nographics', '-projectPath', $root, '-logFile', $log) + $unityArgs |
        ForEach-Object { if ($_ -match '\s') { '"' + $_ + '"' } else { $_ } }
    # Start-Process -Wait so the console waits for Unity.exe, which detaches otherwise.
    $p = Start-Process -FilePath $editor -ArgumentList $all -Wait -PassThru -NoNewWindow
    if ($p.ExitCode -ne 0) {
        Write-Host "Unity exited with $($p.ExitCode). Last lines of ${log}:"
        Get-Content $log -Tail 60 -ErrorAction SilentlyContinue | Out-Host
    }
    return $p.ExitCode
}

switch ($Command) {
    'test-editmode' {
        $results = if ($Arg1) { $Arg1 } else { Join-Path $root 'Logs\editmode-results.xml' }
        # No -quit with -runTests. Exit code 2 means tests failed, 3 means the run could not start.
        $code = Invoke-Unity 'Logs\ci-editmode.log' @('-runTests', '-testPlatform', 'EditMode', '-testResults', $results)
        Write-Host "Results: $results"
        exit $code
    }
    { $_ -in 'build', 'asset-editor' } {
        $target = if ($Arg1) { @{ linux = 'Linux64'; windows = 'Win64'; macos = 'OSXUniversal' }[$Arg1] }
        if (-not $target) { Show-Usage }
        if ($Command -eq 'build') {
            $method = 'OpenSkylines.Editor.PlayerBuild.BuildFromCommandLine'
            $log = "Logs\ci-build-$Arg1.log"
        } else {
            $method = 'OpenSkylines.Editor.AssetEditorBuild.BuildFromCommandLine'
            $log = "Logs\ci-asset-editor-$Arg1.log"
        }
        $unityArgs = @('-quit', '-buildTarget', $target, '-executeMethod', $method)
        if ($Arg2) { $unityArgs += @('-buildOutput', $Arg2) }
        exit (Invoke-Unity $log $unityArgs)
    }
    default { Show-Usage }
}
