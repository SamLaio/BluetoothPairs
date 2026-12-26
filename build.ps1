param([switch] $Test)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$fx = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
$metadata = Get-ChildItem -LiteralPath "${env:ProgramFiles(x86)}\Windows Kits\10\UnionMetadata" -Directory |
    Where-Object { $_.Name -match '^10\.0\.\d+\.\d+$' -and (Test-Path -LiteralPath "$($_.FullName)\Windows.winmd") } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$metadata) { throw 'Windows SDK is required.' }
$refs = @('/nologo','/platform:x64','/optimize+','/codepage:65001','/win32manifest:app.manifest',
    "/r:$fx\System.Runtime.WindowsRuntime.dll","/r:$fx\System.Runtime.dll",
    "/r:$fx\System.Runtime.InteropServices.WindowsRuntime.dll","/r:$($metadata.FullName)\Windows.winmd",
    '/r:System.ServiceProcess.dll','Devices.cs','OfflinePair.cs','PairMaintenance.cs')
New-Item -ItemType Directory -Force -Path bin | Out-Null
New-Item -ItemType Directory -Force -Path qa | Out-Null
& "$fx\csc.exe" /target:winexe /define:MAINTENANCE /out:qa\PairMaintenance.exe @refs
if ($LASTEXITCODE) { throw 'Helper build failed.' }
$hash=(Get-FileHash -LiteralPath qa\PairMaintenance.exe -Algorithm SHA256).Hash
'internal static class Payload { internal const string Hash="'+$hash+'"; }' | Set-Content qa\Payload.cs -Encoding ascii
$refs += '/win32icon:BluetoothPairs.ico'
& "$fx\csc.exe" /target:winexe /out:bin\BluetoothPairs.exe /resource:qa\PairMaintenance.exe,PairMaintenance @refs Window.cs qa\Payload.cs
if ($LASTEXITCODE) { throw 'Build failed.' }
if ($Test) {
    & "$fx\csc.exe" /target:exe /define:READONLY /main:Tests /out:qa\ReadOnly.exe @refs Window.cs Tests.cs
    if ($LASTEXITCODE) { throw 'Test build failed.' }
    & .\qa\ReadOnly.exe
    if ($LASTEXITCODE) { throw 'Test failed.' }
}

