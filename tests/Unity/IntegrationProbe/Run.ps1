# Use a new project at the same relative depth as tests/Unity so UPM resolves the original package.
[CmdletBinding()]
param([string]$ProjectPath, [string]$ReportsPath, [string]$CliPath)
$ErrorActionPreference = 'Stop'
if (!(Get-Command Invoke-UnityVerificationProcess -CommandType Function -ErrorAction SilentlyContinue)) {
    throw 'Use Verify.ps1 -IntegrationsOnly.'
}
$repo = (Resolve-Path -LiteralPath "$ProjectPath/../..").Path
$probe = Join-Path $repo ('artifacts/nav-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
if (Test-Path -LiteralPath $probe) { throw 'Expected an unused probe folder.' }
$version = ((Get-Content -LiteralPath "$ProjectPath/ProjectSettings/ProjectVersion.txt" -First 1) -split ' ')[-1]
$install = & $CliPath editors path $version --format json | ConvertFrom-Json
if (!$install.success) { throw "Editor $version not found." }
$editor = Join-Path $install.data.path 'Editor/Unity.exe'
$running = & $CliPath editors running --format json | ConvertFrom-Json
if (!$running.success -or $running.data.instances.projectPath -contains $probe) { throw 'Cannot verify project is closed.' }

New-Item -ItemType Directory -Path "$probe/Assets/Editor","$probe/Packages","$probe/ProjectSettings" | Out-Null
foreach ($dir in @('Fixtures','Scenes')) {
    Copy-Item -LiteralPath "$ProjectPath/Assets/$dir" -Destination "$probe/Assets" -Recurse
}
foreach ($item in @('ProjectSettings/EditorBuildSettings.asset','ProjectSettings/ProjectVersion.txt',
        'Packages/manifest.json','Packages/packages-lock.json')) {
    Copy-Item -LiteralPath "$ProjectPath/$item" -Destination "$probe/$item"
}
$archives = Join-Path $probe 'Archives'
$cache = Join-Path $repo 'artifacts/nav-deps'
$plugins = Join-Path $probe 'Assets/Plugins'
New-Item -ItemType Directory -Path $plugins,$archives,"$probe/Managed" | Out-Null
New-Item -ItemType Directory -Path $cache -Force | Out-Null
$hashes = @{
    'com.cysharp.unitask-2.5.10.tgz' = 'D739E70A84D49271479E35D77DFF00017261B7216CA339E03CAA4E8ACDFB3BAB'
    'jp.hadashikick.vcontainer-1.20.0.tgz' = '6897F8053B75B0009E89625C7491A907ADAA0D650B1A19D18609097B22DF8A85'
    'com.cysharp.r3-1.3.0.tgz' = '0F33096D53875BF71557EE838F7AC5E7BC102DA644F1E9949D8446EC540485F0'
}
foreach ($name in $hashes.Keys) {
    $pkg = $name.Split('-')[0]
    $file = Join-Path $cache $name
    if (!(Test-Path -LiteralPath $file)) {
        Invoke-WebRequest -Uri "https://package.openupm.com/$pkg/-/$name" -OutFile $file -TimeoutSec 120
    }
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $hashes[$name]) { throw "Archive mismatch $name" }
    Copy-Item -LiteralPath $file -Destination $archives
}
Copy-Item -LiteralPath "$PSScriptRoot/Dependencies/Optional.csproj","$PSScriptRoot/Dependencies/packages.lock.json" -Destination "$probe/Managed"
& dotnet restore "$probe/Managed/Optional.csproj" --locked-mode
if ($LASTEXITCODE) { throw 'Cannot restore R3 dependencies.' }
& dotnet build "$probe/Managed/Optional.csproj" -c Release --no-restore --nologo
if ($LASTEXITCODE) { throw 'Cannot build R3 dependencies.' }
foreach ($assembly in @('R3','Microsoft.Bcl.TimeProvider','Microsoft.Bcl.AsyncInterfaces','System.Threading.Channels',
        'System.ComponentModel.Annotations','System.Runtime.CompilerServices.Unsafe')) {
    Copy-Item -LiteralPath "$probe/Managed/bin/Release/netstandard2.1/$assembly.dll" -Destination $plugins
}
Copy-Item -LiteralPath "$PSScriptRoot/Install.cs" -Destination "$probe/Assets/Editor"
if (Test-Path -LiteralPath "$probe/Temp/UnityLockfile") { throw 'The probe is already open.' }
Write-Output "Integration test project $probe"
$log = Join-Path $ReportsPath 'Integration-Install.log'
$argsList = @('-batchmode','-nographics','-projectPath',$probe,'-executeMethod',
    'USceneGraph.IntegrationProbe.Install.Add','-logFile',$log)
$exitCode = Invoke-UnityVerificationProcess $editor $argsList $probe 480 -CheckDesktop
if ($exitCode -ne 0 -or !(Select-String -LiteralPath $log -SimpleMatch 'USG-TEST Real navigation integrations installed' -Quiet)) {
    throw "Cannot install the integrations. See $log"
}
$log = Join-Path $ReportsPath 'Integration-View.log'
$options = @('run', $probe, '--timeout', '420', '--', '-nographics', '-executeMethod',
    'USceneGraph.IntegrationProbe.Install.PrepareView', '-logFile', $log)
$exitCode = Invoke-UnityVerificationProcess $CliPath $options $probe 480 -CheckDesktop
if ($exitCode -ne 0 -or !(Select-String -LiteralPath $log -SimpleMatch 'USG-TEST Created partial view once' -Quiet)) {
    throw "Cannot prepare the typed view. See $log"
}
$log = Join-Path $ReportsPath 'Integration-Batch.log'
$options = @('run', $probe, '--timeout', '420', '--', '-nographics', '-executeMethod',
    'USceneGraph.IntegrationProbe.Install.PrepareMissing', '-logFile', $log)
$exitCode = Invoke-UnityVerificationProcess $CliPath $options $probe 480 -CheckDesktop
if ($exitCode -ne 0 -or !(Select-String -LiteralPath $log -SimpleMatch 'USG-TEST Batch views added 3' -Quiet)) {
    throw "Cannot prepare batch views. See $log"
}
$log = Join-Path $ReportsPath 'Integration-Scale.log'
$options = @('run', $probe, '--timeout', '420', '--', '-nographics', '-executeMethod',
    'USceneGraph.IntegrationProbe.Install.PrepareScale', '-logFile', $log)
$exitCode = Invoke-UnityVerificationProcess $CliPath $options $probe 480 -CheckDesktop
if ($exitCode -ne 0 -or !(Select-String -LiteralPath $log -SimpleMatch 'USG-TEST Generated 102 screens' -Quiet)) {
    throw "Cannot generate 100 screens. See $log"
}
$play = Join-Path $probe 'Assets/Tests'
New-Item -ItemType Directory -Path $play | Out-Null
Copy-Item -LiteralPath "$PSScriptRoot/PlayMode.cs","$PSScriptRoot/Checks.asmdef" -Destination $play
$xml = Join-Path $ReportsPath 'Integration-PlayMode.xml'
$log = Join-Path $ReportsPath 'Integration-PlayMode.log'
$options = @('test', $probe, '--mode', 'PlayMode', '--output', $xml, '--timeout', '420', '--', '-nographics', '-logFile', $log)
$exitCode = Invoke-UnityVerificationProcess $CliPath $options $probe 480 -CheckDesktop
if ($exitCode -ne 0 -or !(Test-Path -LiteralPath $xml)) { throw "Missing integration test report. See $log" }
[xml]$result = Get-Content -LiteralPath $xml -Raw -Encoding utf8
$run = $result.'test-run'
if ($run.passed -ne 1 -or $run.failed -ne 0 -or $run.skipped -ne 0 -or
    !(Select-String -LiteralPath $log -SimpleMatch 'USG-TEST Generated bootstrap, 100 automatic views' -Quiet) -or
    !(Select-String -LiteralPath $log -SimpleMatch 'USG-TEST Integration scene Held -> Active -> Held -> Absent passed' -Quiet) -or
    !(Select-String -LiteralPath $log -SimpleMatch 'USG-TEST UniTask hooks, R3 subscriptions, VContainer child and shared scope passed' -Quiet)) {
    throw "Integration verification failed. See $xml"
}
Write-Output "Optional integrations passed=$($run.passed) failed=$($run.failed) skipped=$($run.skipped)"
