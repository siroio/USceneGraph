#requires -Version 7.2
[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)

$ErrorActionPreference = 'Stop'
$sample = (Resolve-Path -LiteralPath "$PSScriptRoot/../samples/SharedHarbor").Path
$src = (Resolve-Path -LiteralPath "$PSScriptRoot/../src").Path
$name = (Get-Content -LiteralPath "$src/package.json" -Raw -Encoding utf8 | ConvertFrom-Json).name
$manifest = Get-Content -LiteralPath "$sample/Packages/manifest.json" -Raw -Encoding utf8 | ConvertFrom-Json
$lock = Get-Content -LiteralPath "$sample/Packages/packages-lock.json" -Raw -Encoding utf8 | ConvertFrom-Json
if ($manifest.dependencies.$name -ne 'file:../../../src' -or $lock.dependencies.$name.source -ne 'local') {
    throw 'The sample no longer refers to the local USceneGraph package.'
}
$manifest.dependencies.PSObject.Properties.Remove($name)
$lock.dependencies.$name.source = 'embedded'
$lock.dependencies.$name.version = "file:$name"

function Add-ProjectFile([string]$Path, [string]$Entry) {
    [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $Path, "SharedHarbor/$Entry") | Out-Null
}

function Add-PackageJson([string]$FileName, $Value) {
    $entry = $archive.CreateEntry("SharedHarbor/Packages/$FileName")
    $writer = [IO.StreamWriter]::new($entry.Open())
    try { $writer.WriteLine(($Value | ConvertTo-Json -Depth 32)) }
    finally { $writer.Dispose() }
}

$archive = [IO.Compression.ZipArchive]::new([IO.File]::Create($Destination), [IO.Compression.ZipArchiveMode]::Create)
try {
    Add-ProjectFile "$PSScriptRoot/../LICENSE" 'LICENSE'
    foreach ($file in @('.gitattributes', '.gitignore', 'README.md')) { Add-ProjectFile "$sample/$file" $file }
    foreach ($folder in @('Assets', 'ProjectSettings', 'Guide')) {
        foreach ($file in Get-ChildItem -LiteralPath "$sample/$folder" -File -Recurse -Force) {
            Add-ProjectFile $file.FullName $file.FullName.Substring($sample.Length + 1).Replace('\', '/')
        }
    }
    Add-PackageJson 'manifest.json' $manifest
    Add-PackageJson 'packages-lock.json' $lock
    foreach ($file in Get-ChildItem -LiteralPath $src -File -Recurse -Force) {
        $relative = $file.FullName.Substring($src.Length + 1).Replace('\', '/')
        Add-ProjectFile $file.FullName "Packages/$name/$relative"
    }
}
finally { $archive.Dispose() }
