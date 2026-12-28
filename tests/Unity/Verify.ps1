# Run from any directory. Use the Unity CLI executable, not the Unity Editor executable.
[CmdletBinding()]
param(
    [string]$UnityCli = 'unity',
    [switch]$WindowsPlayer,
    [switch]$CaptureGraphs
)

$ErrorActionPreference = 'Stop'
$project = $PSScriptRoot
$repo = (Resolve-Path -LiteralPath (Join-Path $project '../..')).Path
$output = Join-Path $repo 'artifacts/unity'
$reports = Join-Path $output ('reports-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $reports -Force | Out-Null
Write-Output "Reports in $reports"

foreach ($mode in @('EditMode', 'PlayMode')) {
    $xml = Join-Path $reports "$mode.xml"
    $log = Join-Path $reports "$mode.log"
    if ($CaptureGraphs -and $mode -eq 'EditMode') {
        $started = [DateTime]::UtcNow
        & $UnityCli test $project --mode $mode --output $xml --timeout 420 -- -usgCaptureGraphs -logFile $log
    } else {
        & $UnityCli test $project --mode $mode --output $xml --timeout 420 -- -nographics -logFile $log
    }
    $exitCode = $LASTEXITCODE
    if (!(Test-Path -LiteralPath $xml)) { throw "Missing $mode report. See $log" }
    [xml]$results = Get-Content -LiteralPath $xml -Raw -Encoding utf8
    $run = $results.'test-run'
    Write-Output "$mode passed=$($run.passed) failed=$($run.failed) skipped=$($run.skipped)"
    if ($exitCode -ne 0 -or $run.result -ne 'Passed' -or [int]$run.passed -lt 1 -or
        [int]$run.passed -ne [int]$run.total) {
        $results.SelectNodes('//test-case[failure]') | ForEach-Object {
            Write-Output $_.fullname
            Write-Output $_.failure.message.InnerText
        }
        throw "$mode failed. See $xml and $log"
    }
    Select-String -LiteralPath $log -Pattern '^USG-TEST' | ForEach-Object Line
    if ($CaptureGraphs -and $mode -eq 'EditMode') {
        foreach ($view in @('edit', 'live', 'owners', 'held', 'released', 'blocked', 'authoring', 'docked', 'docked-live', 'preload', 'sources', 'tracking')) {
            $file = Get-Item -LiteralPath (Join-Path $output "graph-$view.png")
            if ($file.Length -eq 0 -or $file.LastWriteTimeUtc -lt $started) { throw "Missing graph capture for $view" }
            Write-Output $file.FullName
        }
    }
}

if (!$WindowsPlayer) { return }
if ($env:OS -ne 'Windows_NT') { throw 'The Windows Player check needs a Windows host.' }

$directory = Join-Path $output 'Windows'
New-Item -ItemType Directory -Path $directory -Force | Out-Null
$exe = Join-Path $directory 'USceneGraphSmoke.exe'
$buildLog = Join-Path $reports 'Build.log'
& $UnityCli build $project --target StandaloneWindows64 --output $exe --timeout 720 --log-file $buildLog --no-tail
if ($LASTEXITCODE -ne 0 -or !(Test-Path -LiteralPath $exe)) { throw "Build failed. See $buildLog" }

$playerLog = Join-Path $reports 'Player.log'
$arguments = @('-batchmode', '-nographics', '-usgSmoke', '-logFile', ('"' + $playerLog + '"'))
$player = Start-Process -FilePath $exe -WorkingDirectory $directory -ArgumentList $arguments -WindowStyle Hidden -PassThru
if (!$player.WaitForExit(95000)) { throw "Player timeout. See $playerLog" }
$player.Refresh()
Select-String -LiteralPath $playerLog -Pattern '^USG-TEST' | ForEach-Object Line
if ($player.ExitCode -ne 0 -or !(Select-String -LiteralPath $playerLog -Pattern '^USG-TEST PASS' -Quiet)) {
    throw "Player failed with exit code $($player.ExitCode). See $playerLog"
}
