# Run from any directory. Use the Unity CLI executable, not the Unity Editor executable.
[CmdletBinding()]
param(
    [string]$UnityCli = 'unity',
    [switch]$WindowsPlayer,
    [switch]$Il2CppOnly,
    [switch]$AllocationsOnly,
    [string]$Il2CppEditor,
    [switch]$PrepareDemo,
    [switch]$CaptureGraphs,
    [string]$AnalyzerDll,
    [switch]$AnalyzerOnly,
    [switch]$Addressables,
    [switch]$Integrations,
    [switch]$IntegrationsOnly,
    [switch]$AddressablesOnly,
    [switch]$Multiplayer,
    [switch]$MultiplayerOnly,
    [string]$EosPackage,
    [string]$SharedHarborArchive,
    [ValidateSet('100', '125', '150', '200')][string]$GraphPanelScale = '100'
)

$ErrorActionPreference = 'Stop'
if ($EosPackage -and !($Multiplayer -or $MultiplayerOnly)) { throw '-EosPackage requires a multiplayer check.' }
if (($Multiplayer -or $MultiplayerOnly) -and ($Il2CppOnly -or $AllocationsOnly -or $AnalyzerOnly -or
    $AddressablesOnly -or $IntegrationsOnly)) { throw 'Do not combine -Multiplayer with an exclusive check.' }
if ($MultiplayerOnly -and ($WindowsPlayer -or $CaptureGraphs -or $AnalyzerDll -or $Addressables -or
    $Integrations -or $PrepareDemo -or $SharedHarborArchive)) { throw 'Use -Multiplayer to include other tests.' }
if ($AllocationsOnly -and ($Il2CppOnly -or $WindowsPlayer -or $CaptureGraphs -or
    $AnalyzerOnly -or $IntegrationsOnly -or $AddressablesOnly)) {
    throw 'Use -AllocationsOnly as a separate Player run.'
}
if (!$CaptureGraphs -and $GraphPanelScale -ne '100') { throw '-GraphPanelScale requires -CaptureGraphs.' }
if ($SharedHarborArchive -and ($AnalyzerOnly -or $IntegrationsOnly -or $AddressablesOnly -or $Il2CppOnly -or $AllocationsOnly)) {
    throw 'The sample requires the regular Editor test suite.'
}
$project = $PSScriptRoot
# Never attach to the user's running project, even for a headless test.
$projectLock = Join-Path $project 'Temp/UnityLockfile'
if (Test-Path -LiteralPath $projectLock) {
    # Unity can leave a stale file after a compilation failure. Never remove it.
    try {
        [System.IO.File]::Open($projectLock, 'Open', 'Read', 'None').Dispose()
    } catch {
        throw 'Project in use. Run verification in a separate checkout of USceneGraph.'
    }
}
$windows = [Environment]::OSVersion.Platform -eq [PlatformID]::Win32NT
if (!$windows -and ($Addressables -or $AddressablesOnly)) { throw 'Addressables verification requires Windows.' }
if (!$windows -and ($WindowsPlayer -or $Il2CppOnly -or $AllocationsOnly)) { throw 'The Windows Player check needs a Windows host.' }
if ($windows -and !('USceneGraph.Verification.WindowsTestDesktop' -as [type])) {
    Add-Type -Path "$project/WindowsTestDesktop.cs", "$project/Assets/Fixtures/TestDesktop.cs"
}
$cli = (Get-Command -Name $UnityCli -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source

function Invoke-UnityVerificationProcess {
    param([string]$Executable, [string[]]$Arguments, [string]$Directory, [int]$Timeout, [switch]$CheckDesktop)
    if ($windows) {
        $name = [USceneGraph.Fixtures.TestDesktop]::Prefix + [guid]::NewGuid().ToString('N')
        if ($CheckDesktop) { $Arguments += @('-usgTestDesktop', $name) }
        return [USceneGraph.Verification.WindowsTestDesktop]::Run($name, $Executable, $Arguments, $Directory, $Timeout)
    }
    & $Executable @Arguments | Out-Host
    return $LASTEXITCODE
}

$repo = (Resolve-Path -LiteralPath (Join-Path $project '../..')).Path
$output = Join-Path $repo 'artifacts/unity'
$reports = Join-Path $output ('reports-' + [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Path $reports -Force | Out-Null
Write-Output "Reports in $reports"

if ($Multiplayer -or $MultiplayerOnly) {
    if (!$windows) { throw 'Multiplayer verification requires Windows.' }
    & "$project/MultiplayerProbe/Run.ps1" -ProjectPath $project -ReportsPath $reports -CliPath $cli -EosPackage $EosPackage
    if ($MultiplayerOnly) { return }
}

if ($Integrations -or $IntegrationsOnly) {
    if (!$windows) { throw 'Optional integration verification requires Windows.' }
    & "$project/IntegrationProbe/Run.ps1" -ProjectPath $project -ReportsPath $reports -CliPath $cli
    if ($IntegrationsOnly) { return }
}

if ($Addressables -or $AddressablesOnly) {
    & "$project/AddressablesProbe/Run.ps1" -ProjectPath $project -ReportsPath $reports -CliPath $cli -Library $AnalyzerDll
    if ($AddressablesOnly) { return }
}

if ($PrepareDemo) {
    $log = Join-Path $reports 'Fixtures.log'
    $options = @('run', $project, '--timeout', '420', '--', '-nographics', '-executeMethod',
        'USceneGraph.Tests.FixtureBuilder.CreateJourney', '-logFile', $log)
    $exitCode = Invoke-UnityVerificationProcess $cli $options $project 480 -CheckDesktop
    if ($exitCode -ne 0 -or !(Select-String -LiteralPath $log -Pattern '^USG-TEST Prepared journey' -Quiet)) {
        throw "Cannot prepare fixtures. See $log"
    }
}

if ($AnalyzerDll) {
    & "$project/AnalyzerProbe/Run.ps1" -Library $AnalyzerDll -ProjectPath $project -ReportsPath $reports -CliPath $cli -CheckBuild:$WindowsPlayer
} elseif ($AnalyzerOnly) {
    throw '-AnalyzerOnly requires -AnalyzerDll.'
}
if ($AnalyzerOnly) { return }

function Invoke-UnityTestMode {
    param([string]$TestProject, [string]$Mode, [string]$ReportFolder, [switch]$Sample)
    $label = if ($Sample) { "SharedHarbor $Mode" } else { $Mode }
    $xml = Join-Path $ReportFolder "$Mode.xml"
    $log = Join-Path $ReportFolder "$Mode.log"
    $options = @('test', $TestProject, '--mode', $Mode, '--output', $xml, '--timeout', '420', '--')
    $capture = !$Sample -and $CaptureGraphs -and $Mode -eq 'EditMode'
    if ($capture) {
        $started = [DateTime]::UtcNow
        $options += @('-usgCaptureGraphs', '-usgPanelScale', $GraphPanelScale)
        $capturePath = if ($GraphPanelScale -eq '100') { $output } else { Join-Path $output "panel-$GraphPanelScale" }
    } else {
        $options += '-nographics'
    }
    $options += @('-logFile', $log)
    Write-Output "Running $label in batch mode..."
    $exitCode = Invoke-UnityVerificationProcess $cli $options $TestProject 480 -CheckDesktop:(!$Sample)
    if (!(Test-Path -LiteralPath $xml)) { throw "Missing $label report. See $log" }
    [xml]$results = Get-Content -LiteralPath $xml -Raw -Encoding utf8
    $run = $results.'test-run'
    Write-Output "$label passed=$($run.passed) failed=$($run.failed) skipped=$($run.skipped)"
    if ($exitCode -ne 0 -or $run.result -ne 'Passed' -or [int]$run.passed -lt 1 -or
        [int]$run.passed -ne [int]$run.total) {
        $results.SelectNodes('//test-case[failure]') | ForEach-Object {
            Write-Output $_.fullname
            Write-Output $_.failure.message.InnerText
        }
        throw "$label failed. See $xml and $log"
    }
    if ($windows -and !$Sample -and !(Select-String -LiteralPath $log -Pattern '^USG-TEST (Editor|PlayMode) verified non-input desktop' -Quiet)) {
        throw "Missing $label desktop verification. See $log"
    }
    Select-String -LiteralPath $log -Pattern '^USG-TEST' | ForEach-Object Line
    if ($capture) {
        foreach ($view in @(
            'empty-scene', 'empty-navigation', 'edit', 'authoring', 'docked', 'docked-settings', 'scene-narrow', 'scene-search',
            'scene-labels', 'scene-links', 'scene-hub', 'workset', 'workset-compact', 'list', 'list-compact', 'list-live',
            'live', 'docked-live', 'live-narrow', 'owners', 'origin', 'held', 'released', 'blocked',
            'route', 'route-compact', 'preload', 'sources', 'tracking', 'stack', 'stack-history', 'stream',
            'navigation', 'navigation-edit', 'navigation-sessions', 'navigation-session-name', 'navigation-options', 'navigation-compact',
            'navigation-narrow', 'navigation-hub', 'navigation-preload', 'navigation-trace'
        )) {
            $file = Get-Item -LiteralPath (Join-Path $capturePath "graph-$view.png")
            if ($file.Length -eq 0 -or $file.LastWriteTimeUtc -lt $started) { throw "Missing graph capture for $view" }
            Write-Output $file.FullName
        }
    }
}

if (!$Il2CppOnly -and !$AllocationsOnly) {
    foreach ($mode in 'EditMode', 'PlayMode') { Invoke-UnityTestMode $project $mode $reports }
}
if ($SharedHarborArchive) {
    $folder = Join-Path $repo ('artifacts/sh-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    if (Test-Path -LiteralPath $folder) { throw 'Sample extraction directory already exists.' }
    Expand-Archive -LiteralPath $SharedHarborArchive -DestinationPath $folder
    $sampleProject = Join-Path $folder 'SharedHarbor'
    $sampleReports = (New-Item -ItemType Directory -Path "$reports/SharedHarbor").FullName
    foreach ($mode in 'EditMode', 'PlayMode') { Invoke-UnityTestMode $sampleProject $mode $sampleReports -Sample }
    $version = (Get-Content -LiteralPath "$repo/src/package.json" -Raw -Encoding utf8 | ConvertFrom-Json).version
    $expected = "USG-TEST SharedHarbor UPM com.siroio.uscenegraph@$version source=Embedded"
    if (!(Select-String -LiteralPath "$sampleReports/EditMode.log" -SimpleMatch $expected -Quiet)) {
        throw 'The sample Editor did not resolve the expected embedded package.'
    }
}

if (!$WindowsPlayer -and !$Il2CppOnly -and !$AllocationsOnly) { return }

$backend = if ($Il2CppOnly) { 'IL2CPP' } else { 'Mono' }
$folder = if ($Il2CppOnly) { 'Windows-IL2CPP' } elseif ($AllocationsOnly) { 'Windows-Allocations' } else { 'Windows' }
$directory = Join-Path $output $folder
New-Item -ItemType Directory -Path $directory -Force | Out-Null
$exe = Join-Path $directory 'USceneGraphSmoke.exe'
$buildLog = Join-Path $reports 'Build.log'
Write-Output "Building Windows Player ($backend)..."
if ($Il2CppOnly -or $AllocationsOnly) {
    $method = if ($Il2CppOnly) { 'BuildIl2Cpp' } else { 'BuildAllocationProbe' }
    $options = @('run', $project, '--timeout', '1500')
    if ($Il2CppOnly -and $Il2CppEditor) { $options += @('--editor-path', (Resolve-Path -LiteralPath $Il2CppEditor).Path) }
    $options += @('--', '-nographics', '-executeMethod', "USceneGraph.Tests.SmokePlayerBuilder.$method",
        '-usgOutput', $exe, '-logFile', $buildLog)
    $buildExit = Invoke-UnityVerificationProcess $cli $options $project 1560 -CheckDesktop
    if ($buildExit -ne 0 -or ($Il2CppOnly -and !(Test-Path -LiteralPath "$directory/GameAssembly.dll")) -or
        !(Select-String -LiteralPath $buildLog -Pattern "^USG-TEST ${backend}.* build verified non-input desktop" -Quiet)) {
        throw "$backend build failed. See $buildLog"
    }
} else {
    $options = @('build', $project, '--target', 'StandaloneWindows64', '--output', $exe, '--timeout', '720',
        '--log-file', $buildLog, '--no-tail')
    $buildExit = Invoke-UnityVerificationProcess $cli $options $project 780
}
if ($buildExit -ne 0 -or !(Test-Path -LiteralPath $exe)) { throw "Build failed. See $buildLog" }

$playerLog = Join-Path $reports 'Player.log'
$arguments = @('-batchmode', '-nographics', '-usgSmoke', '-logFile', $playerLog)
Write-Output 'Running Windows Player in batch mode...'
$playerExit = Invoke-UnityVerificationProcess $exe $arguments $directory 95 -CheckDesktop
Select-String -LiteralPath $playerLog -Pattern '^USG-TEST' | ForEach-Object Line
if ($playerExit -ne 0 -or
    ($AllocationsOnly -and !(Select-String -LiteralPath $playerLog -Pattern '^USG-TEST Alloc Control samples=1000 count=1000$' -Quiet)) -or
    ($AllocationsOnly -and !(Select-String -LiteralPath $playerLog -Pattern '^USG-TEST Alloc PeerLookup samples=1000 count=0$' -Quiet)) -or
    ($AllocationsOnly -and !(Select-String -LiteralPath $playerLog -Pattern '^USG-TEST Alloc Timeline samples=1000 count=0$' -Quiet)) -or
    ($AllocationsOnly -and !(Select-String -LiteralPath $playerLog -Pattern '^USG-TEST Alloc RunShared samples=1000 count=\d+$' -Quiet)) -or
    ($AllocationsOnly -and !(Select-String -LiteralPath $playerLog -Pattern '^USG-TEST Alloc HoldShared samples=1000 count=\d+$' -Quiet)) -or
    ($AllocationsOnly -and !(Select-String -LiteralPath $playerLog -Pattern '^USG-TEST Alloc Idle frames=60 count=0$' -Quiet)) -or
    !(Select-String -LiteralPath $playerLog -Pattern "^USG-TEST Backend $backend" -Quiet) -or
    !(Select-String -LiteralPath $playerLog -Pattern '^USG-TEST Windows Player verified non-input desktop' -Quiet) -or
    !(Select-String -LiteralPath $playerLog -SimpleMatch 'USG-TEST Generated navigation typed session, answer, Cross Back(2)' -Quiet) -or
    !(Select-String -LiteralPath $playerLog -Pattern '^USG-TEST Journey trips=12 .*leaks=0' -Quiet) -or
    !(Select-String -LiteralPath $playerLog -Pattern '^USG-TEST DebugOverlay absent from Player' -Quiet) -or
    !(Select-String -LiteralPath $playerLog -Pattern '^USG-TEST GC sampled=90 alive50=0 alive100=0' -Quiet) -or
    !(Select-String -LiteralPath $playerLog -Pattern '^USG-TEST Soak cycles=100 .*leaks=0' -Quiet) -or
    !(Select-String -LiteralPath $playerLog -Pattern '^USG-TEST PASS' -Quiet)) {
    throw "Player failed with exit code $playerExit. See $playerLog"
}
