# Use a new project at the same relative depth as tests/Unity so UPM resolves the original package.
[CmdletBinding()]
param([string]$ProjectPath, [string]$ReportsPath, [string]$CliPath, [string]$Library)
$ErrorActionPreference = 'Stop'
if (!(Get-Command Invoke-UnityVerificationProcess -CommandType Function -ErrorAction SilentlyContinue)) {
    throw 'Use Verify.ps1 -Addressables.'
}
$repo = (Resolve-Path -LiteralPath "$ProjectPath/../..").Path
$probe = Join-Path $repo ('artifacts/addr-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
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
Copy-Item -LiteralPath "$PSScriptRoot/Install.cs" -Destination "$probe/Assets/Editor"
if (Test-Path -LiteralPath "$probe/Temp/UnityLockfile") { throw 'The probe is already open.' }
Write-Output "Addressables test project $probe"
$log = Join-Path $ReportsPath 'Addressables-Install.log'
$argsList = @('-batchmode','-nographics','-projectPath',$probe,'-executeMethod',
    'USceneGraph.PackageProbe.Install.Addressables','-logFile',$log)
$exitCode = Invoke-UnityVerificationProcess $editor $argsList $probe 480 -CheckDesktop
if ($exitCode -ne 0 -or !(Select-String -LiteralPath $log -SimpleMatch 'USG-TEST UPM added' -Quiet) -or
    (Get-Content "$probe/Packages/manifest.json" -Raw | ConvertFrom-Json).dependencies.'com.unity.addressables' -ne '2.9.1') {
    throw "Cannot install Addressables in the isolated project. See $log"
}
Write-Output 'UPM resolved com.unity.addressables@2.9.1.'

Copy-Item -LiteralPath "$PSScriptRoot/Builder.cs","$PSScriptRoot/CellContent.cs" -Destination "$probe/Assets/Editor"
$log = Join-Path $ReportsPath 'Addressables-Setup.log'
$options = @('run', $probe, '--timeout', '420', '--', '-nographics', '-executeMethod',
    'USceneGraph.PackageProbe.Builder.Setup', '-logFile', $log)
$exitCode = Invoke-UnityVerificationProcess $CliPath $options $probe 480 -CheckDesktop
if ($exitCode -ne 0 -or !(Select-String -LiteralPath $log -SimpleMatch 'USG-TEST two addressable scenes prepared' -Quiet) -or
    !(Select-String -LiteralPath $log -SimpleMatch 'USG-TEST rejected debug-only' -Quiet) -or
    !(Select-String -LiteralPath $log -SimpleMatch 'USG-TEST rejected a group' -Quiet)) {
    throw "Cannot prepare Addressables scene delivery. See $log"
}
Write-Output 'Addressables catalog verified.'

if ($Library) {
    $dll = (Resolve-Path -LiteralPath $Library).Path
    Copy-Item -LiteralPath "$ProjectPath/AnalyzerProbe/Probe.cs" -Destination "$probe/Assets/Editor"
    $log = Join-Path $ReportsPath 'Addressables-Analyzer.log'
    $options = @('run', $probe, '--timeout', '420', '--', '-nographics', '-executeMethod',
        'USceneGraph.Probe.Probe.Install', '-usgAnalyzer', $dll, '-logFile', $log)
    $exitCode = Invoke-UnityVerificationProcess $CliPath $options $probe 480 -CheckDesktop
    if ($exitCode -ne 0 -or !(Select-String -LiteralPath $log -SimpleMatch 'USG-TEST Installed analyzer' -Quiet)) {
        throw "Cannot install analyzer in the Addressables probe. See $log"
    }
    $inputFile = "$probe/Assets/Fixtures/Generated/Scenes.USceneGraph.additionalfile"
    $row = Select-String -LiteralPath $inputFile -Pattern '^addressable PackEast ([a-f0-9]{32}) '
    if (!$row) { throw 'Missing generated Addressables analyzer record.' }
    $guid = $row.Matches[0].Groups[1].Value
    $bad = "$probe/Assets/DirectDelivery.cs"
    if (Test-Path -LiteralPath $bad) { throw 'Expected a fresh negative compiler fixture.' }
    try {
        $source = Get-Content -LiteralPath "$PSScriptRoot/Bad.cs" -Raw
        $source.Replace('__PACK_EAST_GUID__', $guid) | Set-Content -LiteralPath $bad -Encoding utf8
        $log = Join-Path $ReportsPath 'Addressables-Reject.log'
        $options = @('run', $probe, '--timeout', '420', '--', '-nographics', '-executeMethod',
            'USceneGraph.Probe.Probe.Check', '-logFile', $log)
        $exitCode = Invoke-UnityVerificationProcess $CliPath $options $probe 480 -CheckDesktop
        $hits = @(Select-String -LiteralPath $log -Pattern '^Assets[\\/]DirectDelivery\.cs\(\d+,\d+\): error USG005:')
        # Bee and the Editor may echo the same diagnostic using different log encodings.
        $positions = @($hits | ForEach-Object { $_.Matches[0].Value } | Select-Object -Unique)
        if ($exitCode -eq 0 -or $positions.Count -ne 2 -or !($hits.Line -match 'world East') -or !($hits.Line -match $guid)) {
            throw "Unity must reject the two managed constants only. See $log"
        }
        Write-Output 'USG005 rejected direct Addressables loads by address and GUID.'
    }
    finally { [IO.File]::WriteAllText($bad, "// Negative probe removed." + [Environment]::NewLine) }
}

$play = Join-Path $probe 'Assets/Tests'
New-Item -ItemType Directory -Path $play -Force | Out-Null
Copy-Item -LiteralPath "$ProjectPath/Assets/Tests/PlayMode/USceneGraph.PlayMode.Tests.asmdef" -Destination $play
Copy-Item -LiteralPath "$PSScriptRoot/PlayMode.cs" -Destination $play
$xml = Join-Path $ReportsPath 'Addressables-PlayMode.xml'
$log = Join-Path $ReportsPath 'Addressables-PlayMode.log'
$options = @('test', $probe, '--mode', 'PlayMode', '--output', $xml, '--timeout', '420', '--', '-nographics', '-logFile', $log)
$exitCode = Invoke-UnityVerificationProcess $CliPath $options $probe 480 -CheckDesktop
if ($exitCode -ne 0 -or !(Test-Path -LiteralPath $xml) -or
    !(Select-String -LiteralPath $log -SimpleMatch 'USG-TEST Addressables PlayMode verified non-input desktop' -Quiet)) {
    throw "Addressables Play Mode failed. See $log"
}
[xml]$result = Get-Content -LiteralPath $xml -Raw -Encoding utf8
if ($result.'test-run'.result -ne 'Passed' -or [int]$result.'test-run'.passed -ne 1) { throw "See $xml" }
Write-Output 'Addressables Play Mode passed.'

Copy-Item -LiteralPath "$PSScriptRoot/DeliveryPlayer.cs" -Destination "$probe/Assets"
$dir = Join-Path $probe 'Windows'
New-Item -ItemType Directory -Path $dir -Force | Out-Null
$exe = Join-Path $dir 'Delivery.exe'
$log = Join-Path $ReportsPath 'Addressables-Build.log'
$options = @('build',$probe,'--target','StandaloneWindows64','--output',$exe,'--timeout','720','--log-file',$log,'--no-tail')
Write-Output 'Building isolated Player with local Addressables scene bundles...'
$exitCode = Invoke-UnityVerificationProcess $CliPath $options $probe 780
if ($exitCode -ne 0 -or !(Test-Path -LiteralPath $exe)) { throw "Addressables build failed. See $log" }
$log = Join-Path $ReportsPath 'Addressables-Player.log'
$argsList = @('-batchmode','-nographics','-usgAddressables','-logFile',$log)
$exitCode = Invoke-UnityVerificationProcess $exe $argsList $dir 185 -CheckDesktop
Select-String -LiteralPath $log -Pattern '^USG-TEST' | ForEach-Object Line
if ($exitCode -ne 0 -or !(Select-String -LiteralPath $log -SimpleMatch 'USG-TEST PASS Addressables' -Quiet) -or
    !(Select-String -LiteralPath $log -SimpleMatch 'USG-TEST Addressables Player verified non-input desktop' -Quiet) -or
    !(Select-String -LiteralPath $log -SimpleMatch 'streamed=64 observers=2' -Quiet) -or
    !(Select-String -LiteralPath $log -SimpleMatch 'content=64 meshes=64 textures=64 props=8192' -Quiet) -or
    !(Select-String -LiteralPath $log -SimpleMatch 'retainedMeshes=0 retainedTextures=0' -Quiet) -or
    !(Select-String -LiteralPath $log -SimpleMatch 'wrong GUID rolled back' -Quiet) -or
    !(Select-String -LiteralPath $log -SimpleMatch 'extraScenes=0 extraBundles=0' -Quiet)) {
    throw "Addressables Player failed. See $log"
}
