[CmdletBinding()]
param([switch]$SkipInstallerBuild)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$outputRoot = Join-Path $projectRoot 'dist'
$program = Join-Path $outputRoot 'GallineroDesk-Portable-x64\GallineroDesk.exe'
$setup = Join-Path $outputRoot 'GallineroDesk-Setup-x64.msi'
$version = ([Version](Get-Item -LiteralPath $program).VersionInfo.FileVersion).ToString(3)
if (-not $SkipInstallerBuild) { & (Join-Path $PSScriptRoot 'build-msi.ps1'); if (-not $?) { throw 'No se pudo construir el MSI.' } }
if (-not (Test-Path -LiteralPath $setup)) { throw 'Falta el instalador MSI.' }
$name = "GallineroDesk-Otra-PC-$version-x64"
$directory = Join-Path $outputRoot $name
New-Item -ItemType Directory -Path $directory -Force | Out-Null
$kitSetup = Join-Path $directory '1-Instalar-GallineroDesk.msi'
$kitGuide = Join-Path $directory 'LEEME.txt'
$kitMetadata = Join-Path $directory 'paquete.json'
Copy-Item -LiteralPath $setup -Destination $kitSetup -Force
(Get-Content -LiteralPath (Join-Path $projectRoot 'installer\other-pc\LEEME.txt') -Raw).Replace('{{VERSION}}', $version) | Set-Content -LiteralPath $kitGuide -Encoding UTF8
@{
    version=$version
    updates='https://github.com/jesusrc20/gallinerodesk-updates/releases/latest'
    requiresGitHubLogin=$false
    connection='local-code'
    applicationSha256=(Get-FileHash -LiteralPath $program -Algorithm SHA256).Hash
    installerSha256=(Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash
} | ConvertTo-Json | Set-Content -LiteralPath $kitMetadata -Encoding UTF8
$zip = Join-Path $outputRoot ($name + '.zip')
# A strict file list prevents old helpers, credentials, or user-added files from entering the ZIP.
Compress-Archive -LiteralPath @($kitSetup,$kitGuide,$kitMetadata) -DestinationPath $zip -CompressionLevel Optimal -Force
$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
Set-Content -LiteralPath ($zip + '.sha256') -Value ($hash + '  ' + (Split-Path -Leaf $zip)) -Encoding ASCII
Write-Output ("Kit: " + $zip)
Write-Output ("SHA-256: " + $hash)
