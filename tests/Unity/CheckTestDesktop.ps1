# Fast Windows regression check. This does not start Unity or a Player.
[CmdletBinding()]
param([string]$Expected)

$ErrorActionPreference = 'Stop'
if ([Environment]::OSVersion.Platform -ne [PlatformID]::Win32NT) { throw 'This check requires Windows.' }
if (!('USceneGraph.Verification.WindowsTestDesktop' -as [type])) {
    Add-Type -Path "$PSScriptRoot/WindowsTestDesktop.cs", "$PSScriptRoot/Assets/Fixtures/TestDesktop.cs"
}

if ($Expected) {
    if (![USceneGraph.Fixtures.TestDesktop]::IsCurrent($Expected)) { throw 'Unexpected child desktop.' }
    $other = [USceneGraph.Fixtures.TestDesktop]::Prefix + [guid]::NewGuid().ToString('N')
    if ([USceneGraph.Fixtures.TestDesktop]::IsCurrent($other)) { throw 'Accepted a different desktop.' }
    return
}

$name = [USceneGraph.Fixtures.TestDesktop]::Prefix + [guid]::NewGuid().ToString('N')
if ([USceneGraph.Fixtures.TestDesktop]::IsCurrent($name)) { throw 'The caller must not share the test desktop.' }
$hostExe = if ($PSVersionTable.PSEdition -eq 'Core') { 'pwsh.exe' } else { 'powershell.exe' }
$arguments = @('-NoLogo', '-NoProfile', '-NonInteractive', '-WindowStyle', 'Hidden', '-File', $PSCommandPath, '-Expected', $name)
$result = [USceneGraph.Verification.WindowsTestDesktop]::Run($name, (Join-Path $PSHOME $hostExe), $arguments, $PSScriptRoot, 25)
if ($result -ne 0 -or [USceneGraph.Fixtures.TestDesktop]::IsCurrent($name)) {
    throw "Test desktop check failed with exit code $result."
}
Write-Output 'PASS: child on a separate non-input desktop, caller unchanged.'
