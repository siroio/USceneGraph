#requires -Version 7.2
# Verify the committed source, UPM tarball and analyzer zip on an isolated Windows desktop.
[CmdletBinding()]
param(
    [string]$UnityCli = 'unity',
    [switch]$Il2Cpp,
    [string]$Il2CppEditor,
    [switch]$Multiplayer,
    [string]$EosPackage
)
$ErrorActionPreference = 'Stop'
if ($EosPackage) {
    if (!$Multiplayer) { throw '-EosPackage requires -Multiplayer.' }
    $EosPackage = (Resolve-Path -LiteralPath $EosPackage).Path
}
if (!$IsWindows) { throw 'Full verification requires Windows and StandaloneWindows64 support.' }
$root = (Resolve-Path -LiteralPath "$PSScriptRoot/..").Path
Push-Location -LiteralPath $root
try {
    $commit = git rev-parse --verify HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Cannot find the repository commit.' }
    $status = git status --porcelain
    if ($LASTEXITCODE -ne 0 -or $status) { throw 'Release tests use a clean commit. The working tree has changes.' }
    $package = Get-Content src/package.json -Raw -Encoding utf8 | ConvertFrom-Json
    $version = $package.version
    $name = $package.name
    if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(-[\w.-]+)?$' -or $name -ne 'com.siroio.uscenegraph') {
        throw 'Unexpected package identity.'
    }
    $cli = (Get-Command $UnityCli -CommandType Application -ErrorAction Stop | Select-Object -First 1).Source
    $job = Join-Path $root ('artifacts/rc-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
    $out = Join-Path $job 'package'
    $evidence = Join-Path $out "verification-$version"
    $source = "USceneGraph-$version"
    $archive = Join-Path $out "$source.zip"
    $workspace = Join-Path $job $source
    Write-Output "Verifying $commit in $job"
    New-Item -ItemType Directory -Path $evidence | Out-Null
    git archive --format=zip "--prefix=$source/" "--output=$archive" $commit
    if ($LASTEXITCODE -ne 0) { throw 'Could not archive the commit.' }
    Expand-Archive -LiteralPath $archive -DestinationPath $job
    Set-Location -LiteralPath $workspace
    & ./tools/VerifyPackage.ps1 -OutputDirectory $out
    $tarName = "$name-$version.tgz"
    $zip = Join-Path $out "USceneGraph.Roslyn-$version.zip"
    Expand-Archive -LiteralPath $zip -DestinationPath "$job/analyzer"
    $analyzer = "$job/analyzer/USceneGraph.dll"
    $dll = 'tools/USceneGraph.Analyzers/bin/Release/netstandard2.0/USceneGraph.dll'
    if ((Get-FileHash $analyzer).Hash -ne (Get-FileHash $dll).Hash) { throw 'Analyzer archive mismatch.' }

    # Edit only the extracted copy. A clean Library forces installation of the actual tarball.
    $manifestPath = 'tests/Unity/Packages/manifest.json'
    $manifest = Get-Content -LiteralPath $manifestPath -Raw -Encoding utf8 | ConvertFrom-Json
    $manifest.dependencies.$name = "file:../../../../package/$tarName"
    $manifest | ConvertTo-Json -Depth 9 | Set-Content -LiteralPath $manifestPath -Encoding utf8
    & ./tests/Unity/Verify.ps1 -UnityCli $cli -WindowsPlayer -CaptureGraphs -Addressables -Integrations -AnalyzerDll $analyzer `
        -SharedHarborArchive "$out/SharedHarbor-Unity.zip" -Multiplayer:$Multiplayer -EosPackage $EosPackage
    $directory = Get-Item -LiteralPath 'artifacts/unity'
    $report = @(Get-ChildItem -LiteralPath $directory.FullName -Directory -Filter 'reports-*')
    if ($report.Count -ne 1) { throw 'Expected one fresh Unity report directory.' }
    $logs = $report[0].FullName
    if ($Multiplayer) {
        foreach ($sdk in 'NGO','EOS') {
            if (!(Select-String -LiteralPath "$logs/$sdk-Install.log" -SimpleMatch "USG-TEST network UPM $name@$version source=LocalTarball" -Quiet)) {
                throw "$sdk did not use the packaged UPM dependency."
            }
            Copy-Item -LiteralPath "$logs/$sdk-packages-lock.json" -Destination $evidence
        }
    }
    $ilLogs = $null
    if ($Il2Cpp -or $Il2CppEditor) {
        & ./tests/Unity/Verify.ps1 -UnityCli $cli -Il2CppOnly -Il2CppEditor $Il2CppEditor
        $native = @(Get-ChildItem -LiteralPath $directory.FullName -Directory -Filter 'reports-*' |
            Where-Object { $_.FullName -ne $logs })
        if ($native.Count -ne 1) { throw 'Expected one fresh IL2CPP report directory.' }
        $ilLogs = $native[0].FullName
    }
    & ./tests/Unity/Verify.ps1 -UnityCli $cli -AllocationsOnly
    $allocation = @(Get-ChildItem -LiteralPath $directory.FullName -Directory -Filter 'reports-*' |
        Where-Object { $_.FullName -ne $logs -and $_.FullName -ne $ilLogs })
    if ($allocation.Count -ne 1) { throw 'Expected one fresh allocation report directory.' }
    $allocationLog = Join-Path $allocation[0].FullName 'Player.log'
    if (!(Select-String -LiteralPath "$logs/EditMode.log" -SimpleMatch "USG-TEST UPM $name@$version source=LocalTarball" -Quiet)) {
        throw 'The Editor did not use the packaged UPM dependency.'
    }
    if (!(Select-String -LiteralPath "$logs/Addressables-Setup.log" -SimpleMatch "USG-TEST delivery UPM $name@$version source=LocalTarball" -Quiet)) {
        throw 'The Addressables project did not resolve the packaged UPM dependency.'
    }
    if (!(Select-String -LiteralPath "$logs/Integration-Install.log" -SimpleMatch "USG-TEST integrations UPM $name@$version source=LocalTarball" -Quiet)) {
        throw 'The optional integration project did not use the packaged UPM dependency.'
    }
    $optional = @(Get-ChildItem -LiteralPath 'artifacts' -Directory | Where-Object { $_.Name -match '^nav-[0-9a-f]{8}$' })
    if ($optional.Count -ne 1) { throw 'Missing isolated optional integration project.' }
    Copy-Item -LiteralPath "$($optional[0].FullName)/Packages/packages-lock.json" -Destination "$evidence/Integration-packages-lock.json"
    Copy-Item -LiteralPath 'tests/Unity/Packages/packages-lock.json' -Destination $evidence
    $delivery = @(Get-ChildItem -LiteralPath 'artifacts' -Directory -Filter 'addr-*')
    if ($delivery.Count -ne 1) { throw 'Missing isolated Addressables project.' }
    Copy-Item -LiteralPath "$($delivery[0].FullName)/Packages/packages-lock.json" -Destination "$evidence/Addressables-packages-lock.json"
    Get-ChildItem -LiteralPath $logs -File -Filter '*.xml' | Copy-Item -Destination $evidence
    $sampleReports = (New-Item -ItemType Directory -Path "$evidence/SharedHarbor").FullName
    foreach ($mode in 'EditMode', 'PlayMode') {
        Copy-Item -LiteralPath "$logs/SharedHarbor/$mode.xml" -Destination $sampleReports
    }
    Get-ChildItem -LiteralPath $directory.FullName -File -Filter 'graph-*.png' | Copy-Item -Destination $evidence
    $summary = Join-Path $evidence 'verification.txt'
    "Commit $commit" | Set-Content -LiteralPath $summary -Encoding utf8
    "[SharedHarbor/EditMode.log]" | Add-Content -LiteralPath $summary -Encoding utf8
    Select-String -LiteralPath "$logs/SharedHarbor/EditMode.log" -Pattern '^USG-TEST SharedHarbor UPM ' |
        ForEach-Object Line | Add-Content -LiteralPath $summary -Encoding utf8
    [xml]$unit = Get-Content -LiteralPath "$evidence/USceneGraph.Core.Tests.trx" -Raw -Encoding utf8
    $scale = $unit.SelectNodes("//*[local-name()='UnitTestResult' and contains(@testName, 'WalkTwoObserversAcrossTheMap')]//*[local-name()='StdOut']")
    if ($scale.Count -ne 1 -or $scale[0].InnerText -notmatch 'USG-TEST grid=10000') { throw 'Missing world scale evidence.' }
    "[WorldScaleTests]" | Add-Content -LiteralPath $summary -Encoding utf8
    $scale[0].InnerText.Trim() | Add-Content -LiteralPath $summary -Encoding utf8
    $replay = $unit.SelectNodes("//*[local-name()='UnitTestResult']//*[local-name()='StdOut' and contains(., 'USG-TEST Replay ticks=2048')]")
    if ($replay.Count -ne 1) { throw 'Missing replay evidence.' }
    $replay[0].InnerText.Trim() | Add-Content -LiteralPath $summary -Encoding utf8
    "[AllocationTests]" | Add-Content -LiteralPath $summary -Encoding utf8
    $allocationTests = $unit.SelectNodes("//*[local-name()='UnitTestResult']//*[local-name()='StdOut' and contains(., 'USG-TEST Alloc ')]")
    if (!$allocationTests.Count) { throw 'Missing allocation test evidence.' }
    $allocationTests | ForEach-Object { $_.InnerText.Trim() } | Add-Content -LiteralPath $summary -Encoding utf8
    "[Allocation-Player.log]" | Add-Content -LiteralPath $summary -Encoding utf8
    Select-String -LiteralPath $allocationLog -Encoding utf8 -Pattern '^USG-TEST Alloc ' |
        ForEach-Object Line | Add-Content -LiteralPath $summary -Encoding utf8
    foreach ($log in Get-ChildItem -LiteralPath $logs -File -Filter '*.log' | Sort-Object Name) {
        "[$($log.Name)]" | Add-Content -LiteralPath $summary -Encoding utf8
        Select-String -LiteralPath $log.FullName -Encoding utf8 -Pattern '^USG-TEST|^USG-NET|^Assets.*USG00[1-79]: (必須|自身|未登録|ライフ|管理|取得|解析)|USG009 生成物が古い' |
            ForEach-Object Line | Select-Object -Unique | Add-Content -LiteralPath $summary -Encoding utf8
    }
    if ($ilLogs) {
        foreach ($file in @('Build.log', 'Player.log')) {
            "[IL2CPP-$file]" | Add-Content -LiteralPath $summary -Encoding utf8
            Select-String -LiteralPath "$ilLogs/$file" -Encoding utf8 -Pattern '^USG-TEST' |
                ForEach-Object Line | Select-Object -Unique | Add-Content -LiteralPath $summary -Encoding utf8
        }
    }
    Get-ChildItem -LiteralPath $out -File | Sort-Object Name | ForEach-Object {
        $hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
        "$hash  $($_.Name)"
    } | Set-Content -LiteralPath "$evidence/SHA256SUMS" -Encoding ascii
    Write-Output "Verified release files in $out"
}
finally { Pop-Location }
