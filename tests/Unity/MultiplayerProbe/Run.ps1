#requires -Version 7.2
[CmdletBinding()]
param([string]$ProjectPath, [string]$ReportsPath, [string]$CliPath, [string]$EosPackage)
$ErrorActionPreference = 'Stop'
if (!(Get-Command Invoke-UnityVerificationProcess -CommandType Function -ErrorAction SilentlyContinue)) {
    throw 'Use Verify.ps1 -Multiplayer.'
}
$root = (Resolve-Path -LiteralPath "$ProjectPath/../..").Path
$version = ((Get-Content -LiteralPath "$ProjectPath/ProjectSettings/ProjectVersion.txt" -First 1) -split ' ')[-1]
$install = & $CliPath editors path $version --format json | ConvertFrom-Json
if (!$install.success) { throw "Editor $version not found." }
$editor = Join-Path $install.data.path 'Editor/Unity.exe'

function New-MultiplayerProject {
    param([string]$Name, [switch]$WithEos)
    $path = Join-Path $root ("artifacts/$Name-" + [guid]::NewGuid().ToString('N').Substring(0, 8))
    if (Test-Path -LiteralPath $path) { throw 'Expected an unused project folder.' }
    New-Item -ItemType Directory -Path "$path/Assets/Editor","$path/Packages","$path/ProjectSettings" | Out-Null
    foreach ($dir in 'Fixtures','Scenes') {
        Copy-Item -LiteralPath "$ProjectPath/Assets/$dir" -Destination "$path/Assets" -Recurse
    }
    foreach ($file in 'ProjectSettings/EditorBuildSettings.asset','ProjectSettings/ProjectVersion.txt',
            'Packages/manifest.json','Packages/packages-lock.json') {
        Copy-Item -LiteralPath "$ProjectPath/$file" -Destination "$path/$file"
    }
    Copy-Item -LiteralPath "$PSScriptRoot/Install.cs" -Destination "$path/Assets/Editor"
    $log = Join-Path $ReportsPath "$Name-Install.log"
    $options = @('-batchmode','-nographics','-noaudio','-projectPath',$path,'-executeMethod',
        'USceneGraph.MultiplayerProbe.Install.Packages','-logFile',$log)
    if ($WithEos) {
        $nameOnDisk = 'com.playeveryware.eos-6.3.2.tgz'
        $archive = Join-Path $path $nameOnDisk
        if ($EosPackage) {
            Copy-Item -LiteralPath $EosPackage -Destination $archive
        } else {
            $ProgressPreference = 'SilentlyContinue'
            Invoke-WebRequest -Uri "https://package.openupm.com/com.playeveryware.eos/-/$nameOnDisk" -OutFile $archive
        }
        $hash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
        if ($hash -ne 'EC3249F5BC626144976602ECFCD12DC67026DE059E75BD923F38E878D9912CBB') {
            throw 'Unexpected EOS SDK archive. Check the file before installation.'
        }
        $options += '-usgEos'
    }
    $code = Invoke-UnityVerificationProcess $editor $options $path 520 -CheckDesktop
    if ($code -ne 0 -or !(Select-String -LiteralPath $log -Pattern '^USG-TEST UPM ready' -Quiet)) {
        throw "UPM setup failed. See $log"
    }
    return $path
}

function Invoke-MultiplayerRound {
    param([string]$Exe, [int]$Delay)
    $socket = [System.Net.Sockets.UdpClient]::new([System.Net.IPEndPoint]::new([System.Net.IPAddress]::Loopback, 0))
    try { $port = $socket.Client.LocalEndPoint.Port } finally { $socket.Dispose() }
    $jobs = @()
    $passed = 0
    try {
        foreach ($role in 'server','client','late') {
            $log = Join-Path $ReportsPath "NGO-$Delay-$role.log"
            if (Test-Path -LiteralPath $log) { throw "Stale $log" }
            $job = Start-ThreadJob -ArgumentList $Exe,$log,$role,$port,$Delay -ScriptBlock {
                param($Exe, $log, $role, $port, $delay)
                $ErrorActionPreference = 'Stop'
                $desk = [USceneGraph.Fixtures.TestDesktop]::Prefix + [guid]::NewGuid().ToString('N')
                $options = @('-batchmode','-nographics','-noaudio','-logFile',$log,'-usgRole',$role,[string]$port,
                    '-usgDelay',[string]$delay,'-usgTestDesktop',$desk)
                $code = [USceneGraph.Verification.WindowsTestDesktop]::Run($desk, $Exe, $options, (Split-Path $Exe -Parent), 140)
                return @{ Role = $role; Code = $code; Log = $log }
            }
            $jobs += $job
            if ($role -eq 'late') { break }
            $marker = if ($role -eq 'server') { '^USG-NET LISTEN' } else { '^USG-NET JOIN-NEXT' }
            $deadline = [DateTime]::UtcNow.AddSeconds(45)
            $ready = $false
            while ($job.State -in 'Running','NotStarted' -and [DateTime]::UtcNow -lt $deadline) {
                if ((Test-Path -LiteralPath $log) -and (Select-String -LiteralPath $log -Pattern $marker -Quiet)) {
                    $ready = $true
                    break
                }
                Start-Sleep -Milliseconds 100
            }
            if (!$ready) { break }
        }
        foreach ($job in $jobs) {
            $run = Receive-Job -Job $job -Wait
            if (!(Test-Path -LiteralPath $run.Log)) { throw "Missing $($run.Log)" }
            $lines = @(Select-String -LiteralPath $run.Log -Pattern '^USG-NET' | ForEach-Object Line)
            $lines | Write-Output
            if ($run.Code -ne 0 -or $lines -notcontains "USG-NET PASS role=$($run.Role) delay=$Delay") { continue }
            if ($lines -notcontains 'USG-NET confirmed guard=200 health=1 revoked knockout' -or
                $lines -notcontains 'USG-NET loads east=1 west=1 terrain=1 result=0') { continue }
            if ($Delay -gt 0 -and $lines -notcontains "USG-NET UTP delay=$($Delay)ms jitter=6ms loss=2%") { continue }
            if ($run.Role -eq 'server' -and $lines -notcontains 'USG-NET ready=4/12 starts=2 audio owners=2,1,0') { continue }
            if ($run.Role -eq 'late' -and $lines -notcontains 'USG-NET snapshot=2') { continue }
            if (Select-String -LiteralPath $run.Log -Pattern '^[\w.]+Exception:|^Network simulator is not|^Error:' -Quiet) { continue }
            $passed++
        }
    } finally {
        foreach ($job in $jobs) {
            Wait-Job -Job $job | Out-Null
            Remove-Job -Job $job
        }
    }
    if ($passed -ne 3) { throw "Failed multiplayer round with delay $Delay. See $ReportsPath/NGO-$Delay-*.log" }
}

Write-Output 'Preparing Netcode for GameObjects...'
$ngo = New-MultiplayerProject 'NGO'
Copy-Item -LiteralPath "$PSScriptRoot/ReadySignal.cs","$PSScriptRoot/NetworkMatch.cs" -Destination "$ngo/Assets"
Copy-Item -LiteralPath "$PSScriptRoot/MultiplayerBuild.cs" -Destination "$ngo/Assets/Editor"
$build = Join-Path $ReportsPath 'NGO-Build.log'
$player = Join-Path (New-Item -ItemType Directory -Path "$ngo/Build").FullName 'Link.exe'
$options = @('run',$ngo,'--timeout','660','--','-nographics','-noaudio','-executeMethod',
    'MultiplayerBuild.Build','-logFile',$build,'-usgOutput',$player)
$code = Invoke-UnityVerificationProcess $CliPath $options $ngo 730 -CheckDesktop
if ($code -ne 0 -or !(Test-Path -LiteralPath $player) -or
    !(Select-String -LiteralPath $build -Pattern '^USG-TEST NGO build on non-input desktop' -Quiet)) {
    throw "Failed to build the NGO players. See $build"
}
Copy-Item -LiteralPath "$ngo/Packages/packages-lock.json" -Destination "$ReportsPath/NGO-packages-lock.json"
Invoke-MultiplayerRound $player 0
Invoke-MultiplayerRound $player 45

Write-Output 'Preparing the combined EOS and Netcode project...'
$eos = New-MultiplayerProject 'EOS' -WithEos
New-Item -ItemType Directory -Path "$eos/Assets/EosTest" | Out-Null
Copy-Item -LiteralPath "$PSScriptRoot/EosLobbyTests.cs","$PSScriptRoot/USceneGraph.EOS.Tests.asmdef" -Destination "$eos/Assets/EosTest"
$log = Join-Path $ReportsPath 'EOS-PlayMode.log'
$xml = Join-Path $ReportsPath 'EOS-PlayMode.xml'
$options = @('test',$eos,'--mode','PlayMode','--filter','USceneGraph.Tests.EosLobbyTests','--output',$xml,
    '--timeout','420','--','-nographics','-noaudio','-logFile',$log)
$code = Invoke-UnityVerificationProcess $CliPath $options $eos 480 -CheckDesktop
if ($code -ne 0 -or !(Test-Path -LiteralPath $xml)) { throw "EOS test failed. See $log" }
[xml]$results = Get-Content -LiteralPath $xml -Raw -Encoding utf8
$run = $results.'test-run'
if ($run.result -ne 'Passed' -or [int]$run.passed -lt 1 -or [int]$run.total -ne [int]$run.passed -or
    !(Select-String -LiteralPath $log -Pattern '^USG-NET NGO host and EOS share ownership' -Quiet)) {
    throw "Incomplete EOS coverage. See $xml and $log"
}
Copy-Item -LiteralPath "$eos/Packages/packages-lock.json" -Destination "$ReportsPath/EOS-packages-lock.json"
Select-String -LiteralPath $log -Pattern '^USG-NET' | ForEach-Object Line
Write-Output "Verified NGO and EOS. Reports in $ReportsPath"
