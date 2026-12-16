param([string]$OutputPath = (Join-Path $PSScriptRoot 'Soso-Network-Tools.exe'))

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
$vsInstaller = 'C:\Program Files (x86)\Microsoft Visual Studio\Installer'
if (Test-Path -LiteralPath (Join-Path $vsInstaller 'vswhere.exe')) {
    $env:PATH = "$vsInstaller;$env:PATH"
}
$stage = Join-Path ([System.IO.Path]::GetTempPath()) ('lantern-build-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
try {
    $publish = Join-Path $stage 'app'
    $native = Join-Path $stage 'native'
    $packager = New-Item -ItemType Directory -Path (Join-Path $stage 'packager') -Force
    dotnet publish (Join-Path $PSScriptRoot 'winui/LanternNetwork.WinUI.csproj') -c Release -o $publish
    dotnet publish (Join-Path $PSScriptRoot 'native/Lantern.Native/Lantern.Native.csproj') -c Release -r win-x64 -o $native
    Copy-Item (Join-Path $native 'Lantern.Native.dll') $publish
    Get-ChildItem $publish -Recurse -File -Filter '*.pdb' | Remove-Item
    Copy-Item (Join-Path $PSScriptRoot 'packager/Program.cs'), (Join-Path $PSScriptRoot 'packager/LanternPackager.csproj'), (Join-Path $PSScriptRoot 'winui/Assets/SosoNetwork.ico') $packager.FullName
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    [System.IO.Compression.ZipFile]::CreateFromDirectory($publish, (Join-Path $packager.FullName 'payload.zip'))
    dotnet publish (Join-Path $packager.FullName 'LanternPackager.csproj') -c Release -o (Join-Path $stage 'release')
    Copy-Item (Join-Path $stage 'release/SosoNetworkTools.exe') $OutputPath -Force
    Get-Item $OutputPath
}
finally {
    if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
}
