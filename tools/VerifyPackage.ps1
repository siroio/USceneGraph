#requires -Version 7.2
[CmdletBinding()]
param([string]$OutputDirectory = 'artifacts/ci')
$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath "$PSScriptRoot/.."
try {
    $package = Get-Content src/package.json -Raw -Encoding utf8 | ConvertFrom-Json
    $name = $package.name
    $version = $package.version
    if ($name -ne 'com.siroio.uscenegraph' -or $version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(-[\w.-]+)?$') {
        throw 'Unexpected package identity.'
    }
    $analyzer = [xml](Get-Content tools/USceneGraph.Analyzers/USceneGraph.Analyzers.csproj -Raw)
    if ($analyzer.Project.PropertyGroup.Version -ne $version) { throw 'Analyzer and UPM versions differ.' }
    $license = Get-Content -LiteralPath LICENSE -Raw -Encoding utf8
    if ($package.license -ne 'MIT' -or $analyzer.Project.PropertyGroup.PackageLicenseExpression -ne $package.license -or
        $license -cne (Get-Content -LiteralPath src/LICENSE.md -Raw -Encoding utf8)) { throw 'Package license mismatch.' }
    $out = (New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
    $evidence = Join-Path $out "verification-$version"
    New-Item -ItemType Directory -Path $evidence -Force | Out-Null
    dotnet restore USceneGraph.sln --locked-mode
    if ($LASTEXITCODE -ne 0) { throw 'Dependency restore failed.' }
    $report = 'package-' + [guid]::NewGuid().ToString('N') + '.trx'
    dotnet test USceneGraph.sln --no-restore -c Release --nologo --logger "trx;LogFileName=$report"
    if ($LASTEXITCODE -ne 0) { throw 'The source tests failed.' }
    foreach ($suite in @('tests/USceneGraph.Core.Tests', 'verification/USceneGraph.Specs')) {
        $trx = @(Get-ChildItem -LiteralPath "$suite/TestResults" -Filter $report)
        if ($trx.Count -ne 1) { throw "Missing test evidence in $suite" }
        $counts = ([xml](Get-Content -LiteralPath $trx[0].FullName -Raw -Encoding utf8)).TestRun.ResultSummary.Counters
        if ([int]$counts.total -le 0 -or $counts.total -ne $counts.passed) { throw "Incomplete tests in $suite" }
        Copy-Item -LiteralPath $trx[0].FullName -Destination "$evidence/$(Split-Path $suite -Leaf).trx"
    }

    npm pack ./src --offline --ignore-scripts --pack-destination $out --silent
    if ($LASTEXITCODE -ne 0) { throw 'UPM pack failed.' }
    $tarName = "$name-$version.tgz"
    $tarball = Join-Path $out $tarName
    $entries = @(tar -tf $tarball)
    if ($LASTEXITCODE -ne 0 -or !$entries) { throw 'UPM package unreadable.' }
    $prefix = (Resolve-Path src).Path
    $expected = Get-ChildItem -LiteralPath $prefix -Recurse -File -Force | ForEach-Object {
        'package/' + $_.FullName.Substring($prefix.Length + 1).Replace('\','/')
    }
    $mismatch = Compare-Object $expected $entries -CaseSensitive
    if ($mismatch) { throw "Unexpected UPM entries: $($mismatch.InputObject -join ', ')" }

    $dll = 'tools/USceneGraph.Analyzers/bin/Release/netstandard2.0/USceneGraph.dll'
    $binary = (Resolve-Path -LiteralPath $dll).Path
    $reader = [System.Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($binary))
    try {
        foreach ($entry in $reader.ReadDebugDirectory()) {
            if ($entry.Type -ne 'CodeView') { continue }
            $path = $reader.ReadCodeViewDebugDirectoryData($entry).Path.Replace('\', '/')
            if (!$path.StartsWith('/_/USceneGraph/')) { throw 'Analyzer contains a local PDB path.' }
        }
    }
    finally { $reader.Dispose() }
    $zip = Join-Path $out "USceneGraph.Roslyn-$version.zip"
    Compress-Archive -LiteralPath $dll, 'tools/USceneGraph.Analyzers/README.md', 'LICENSE' -DestinationPath $zip -Force
    $archive = [System.IO.Compression.ZipFile]::OpenRead($zip)
    try {
        if (!$archive.GetEntry('LICENSE') -or !$archive.GetEntry('USceneGraph.dll')) { throw 'Incomplete analyzer ZIP.' }
    }
    finally { $archive.Dispose() }
    $sample = Join-Path $out 'SharedHarbor-Unity.zip'
    & "$PSScriptRoot/PackSharedHarbor.ps1" -Destination $sample
    $archive = [System.IO.Compression.ZipFile]::OpenRead($sample)
    try {
        $embedded = "SharedHarbor/Packages/$name/"
        $files = $archive.Entries | Where-Object { $_.FullName.StartsWith($embedded) } |
            ForEach-Object { 'package/' + $_.FullName.Substring($embedded.Length) }
        if (Compare-Object $entries $files -CaseSensitive) { throw 'Sample and UPM contents differ.' }
        foreach ($required in @('LICENSE', 'Assets/Scenes/Bootstrap.unity', 'ProjectSettings/ProjectVersion.txt',
            'Packages/packages-lock.json', 'Packages/manifest.json')) {
            if (!$archive.GetEntry("SharedHarbor/$required")) { throw "Sample missing $required" }
        }
    }
    finally { $archive.Dispose() }
    Write-Output "Verified .NET tests and packages in $out"
}
finally { Pop-Location }
