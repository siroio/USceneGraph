# Invoked by Verify.ps1 so every child inherits its non-input desktop wrapper.
[CmdletBinding()]
param([string]$Library, [string]$ProjectPath, [string]$ReportsPath, [string]$CliPath, [switch]$CheckBuild)
$ErrorActionPreference = 'Stop'
if (!(Get-Command Invoke-UnityVerificationProcess -CommandType Function -ErrorAction SilentlyContinue)) {
    throw 'Use Verify.ps1 -AnalyzerDll <path>.'
}
$libraryPath = (Resolve-Path -LiteralPath $Library).Path
$probe = Join-Path $ReportsPath 'Probe'
if (Test-Path -LiteralPath $probe) { throw 'The analyzer probe requires a fresh folder.' }
New-Item -ItemType Directory -Path "$probe/Packages","$probe/Assets/Editor" | Out-Null
Copy-Item -LiteralPath "$ProjectPath/ProjectSettings" -Destination $probe -Recurse
foreach ($folder in @('Fixtures','Scenes','Tests')) {
    Copy-Item -LiteralPath "$ProjectPath/Assets/$folder" -Destination "$probe/Assets" -Recurse
}
Copy-Item -LiteralPath "$PSScriptRoot/Probe.cs" -Destination "$probe/Assets/Editor/"
$manifest = Get-Content -LiteralPath "$ProjectPath/Packages/manifest.json" -Encoding utf8 -Raw | ConvertFrom-Json
$dependency = $manifest.dependencies.'com.siroio.uscenegraph'
if (!$dependency.StartsWith('file:')) { throw 'Use the local test package.' }
$local = (Resolve-Path -LiteralPath (Join-Path "$ProjectPath/Packages" $dependency.Substring(5))).Path
$manifest.dependencies.'com.siroio.uscenegraph' = 'file:' + $local.Replace('\','/')
$manifest | ConvertTo-Json -Depth 9 | Set-Content -LiteralPath "$probe/Packages/manifest.json" -Encoding utf8

function Invoke-AnalyzerStep {
    param([string]$Name, [string]$Method, [string[]]$Expect)
    $log = Join-Path $ReportsPath "Analyzer-$Name.log"
    Write-Output "Checking analyzer $Name in an isolated Unity project..."
    $options = @('run', $probe, '--timeout', '420', '--', '-nographics', '-executeMethod',
        "USceneGraph.Probe.Probe.$Method", '-usgAnalyzer', $libraryPath, '-logFile', $log)
    $exitCode = Invoke-UnityVerificationProcess $CliPath $options $probe 480 -CheckDesktop
    $shouldFail = $Name -eq 'Reject'
    if (($exitCode -ne 0) -ne $shouldFail) { throw "Unexpected analyzer result $exitCode. See $log" }
    foreach ($message in $Expect) {
        if (!(Select-String -LiteralPath $log -SimpleMatch $message -Quiet)) { throw "Missing $message. See $log" }
    }
    Select-String -LiteralPath $log -Encoding utf8 -Pattern '^USG-TEST|(error|warning) USG00[1-79]' | ForEach-Object Line |
        Where-Object { $_ -match '^USG-TEST|^Assets.*USG00[1-79]: (必須|自身|未登録|ライフ|管理|取得|解析)' } | Select-Object -Unique -First 12
}

Invoke-AnalyzerStep 'Install' 'Install' @('USG-TEST Installed analyzer')
Invoke-AnalyzerStep 'Scope' 'Check' @('USG-TEST Analyzer verified')
$file = "$probe/Assets/Fixtures/Generated/Scenes.USceneGraph.additionalfile"
$original = [IO.File]::ReadAllBytes($file)
$bad = "$probe/Assets/Fixtures/NegativeRules.cs"
try {
    Copy-Item -LiteralPath "$PSScriptRoot/Bad.cs" -Destination $bad
    [IO.File]::AppendAllLines($file, [string[]]@(
        'requires Terrain A', 'requires Audio Audio', 'requires B Unknown', 'service Audio B', 'bad-format'
    ))
    Invoke-AnalyzerStep 'Reject' 'Check' @(
        'error USG001','error USG002','error USG003','error USG004','error USG005',
        'warning USG006','error USG007','error USG009'
    )
    foreach ($method in @('ConfirmThroughAsync', 'LeaveAsync', 'DisposeAsync')) {
        if (!(Select-String -LiteralPath "$ReportsPath/Analyzer-Reject.log" -Pattern "USG004.*\($method\)" -Quiet)) {
            throw "Expected USG004 for $method in the Unity compiler."
        }
    }
    foreach ($method in @('AcquireAsync', 'RunAsync', 'HoldAsync')) {
        foreach ($code in @('USG004', 'USG006')) {
            if (!(Select-String -LiteralPath "$ReportsPath/Analyzer-Reject.log" -Pattern "$code.*\($method\)" -Quiet)) {
                throw "Expected $code for $method in the Unity compiler."
            }
        }
    }
}
finally {
    [IO.File]::WriteAllBytes($file, $original)
    [IO.File]::WriteAllText($bad, "// Negative probe removed." + [Environment]::NewLine)
}
Invoke-AnalyzerStep 'Recover' 'Check' @('USG-TEST Analyzer verified')

# Exercise the actual build hook with stale generated content in the disposable probe.
if ($CheckBuild) {
    $source = "$probe/Assets/Fixtures/Generated/SceneSources.json"
    $original = [IO.File]::ReadAllBytes($source)
    $log = Join-Path $ReportsPath 'Analyzer-StaleBuild.log'
    $target = Join-Path $ReportsPath 'Stale/ShouldNotBuild.exe'
    try {
        [IO.File]::AppendAllText($source, " ")
        $options = @('build', $probe, '--target', 'StandaloneWindows64', '--output', $target, '--timeout', '720',
            '--log-file', $log, '--no-tail')
        Write-Output 'Checking that stale generated files block a real build...'
        $result = Invoke-UnityVerificationProcess $CliPath $options $probe 780
        if ($result -eq 0 -or (Test-Path -LiteralPath $target) -or
            !(Select-String -LiteralPath $log -SimpleMatch 'USG009' -Quiet) -or
            !(Select-String -LiteralPath $log -SimpleMatch 'Generated/SceneSources.json' -Quiet)) {
            throw "Expected USG009 for stale SceneSources.json. See $log"
        }
        Write-Output 'USG-TEST USG009 rejected a stale build before emitting the Player'
    }
    finally { [IO.File]::WriteAllBytes($source, $original) }
}
