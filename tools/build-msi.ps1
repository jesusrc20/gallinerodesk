[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$program = Join-Path $projectRoot 'dist\GallineroDesk-Portable-x64\GallineroDesk.exe'
$output = Join-Path $projectRoot 'dist\GallineroDesk-Setup-x64.msi'
$version = ([Version](Get-Item -LiteralPath $program).VersionInfo.FileVersion).ToString(3)
$toolDirectory = Join-Path $projectRoot 'dist\build-tools\wix5'
$wix = Join-Path $toolDirectory 'wix.exe'
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet10\dotnet.exe'
if (-not (Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source }
if (-not $dotnet) { $dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe' }
$env:DOTNET_ROOT = Split-Path -Parent $dotnet
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_ROLL_FORWARD = 'LatestMajor'
if (-not (Test-Path -LiteralPath $wix)) {
    & $dotnet tool install wix --version 5.0.2 --tool-path $toolDirectory
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo preparar WiX para construir el MSI.' }
}
& $wix build (Join-Path $projectRoot 'installer\GallineroDesk.wxs') -arch x64 -d "ProgramExe=$program" -d "ProgramVersion=$version" -d ("ProgramIcon=" + (Join-Path $projectRoot 'src\ReaRemote\Assets\GallineroDesk.ico')) -o $output
if ($LASTEXITCODE -ne 0 -or -not (Test-Path -LiteralPath $output)) { throw 'No se pudo generar el MSI.' }
Get-Item -LiteralPath $output | Select-Object FullName,Length
