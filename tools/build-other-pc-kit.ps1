[CmdletBinding()]
param([string]$GitHubCliVersion = '2.103.3', [switch]$SkipInstallerBuild)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$outputRoot = Join-Path $projectRoot 'dist'
$program = Join-Path $outputRoot 'GallineroDesk-Portable-x64\GallineroDesk.exe'
$setup = Join-Path $outputRoot 'GallineroDesk-Setup-x64.msi'
$versionInfo = (Get-Item -LiteralPath $program).VersionInfo.FileVersion
$version = ([Version]$versionInfo).ToString(3)
$kitName = "GallineroDesk-Otra-PC-$version-x64"
$kitDirectory = Join-Path $outputRoot $kitName
$zipPath = Join-Path $outputRoot ($kitName + '.zip')
if ((Test-Path -LiteralPath $kitDirectory) -or (Test-Path -LiteralPath $zipPath)) { throw 'Ya existe este kit. Conserva o aparta la copia anterior antes de generar otra.' }
if ($GitHubCliVersion -notmatch '^\d+\.\d+\.\d+$') { throw 'La version de GitHub CLI debe tener formato X.Y.Z.' }
if (-not $SkipInstallerBuild) {
    & (Join-Path $projectRoot 'tools\build-msi.ps1')
    if (-not $?) { throw 'No se pudo construir el instalador.' }
}
if (-not (Test-Path -LiteralPath $setup)) { throw 'Falta el instalador.' }

# Public official release, with the archive SHA-256 supplied by GitHub.
$headers = @{'User-Agent'='GallineroDesk-Kit-Builder';Accept='application/vnd.github+json'}
$release = Invoke-RestMethod -Uri "https://api.github.com/repos/cli/cli/releases/tags/v$GitHubCliVersion" -Headers $headers
$assetName = "gh_${GitHubCliVersion}_windows_amd64.zip"
$asset = $release.assets | Where-Object { $_.name -eq $assetName } | Select-Object -First 1
if (-not $asset -or $asset.digest -notmatch '^sha256:([a-fA-F0-9]{64})$') { throw 'GitHub no publico un SHA-256 valido para GitHub CLI.' }
$expectedArchiveHash = $asset.digest.Substring(7)
$cacheDirectory = Join-Path $outputRoot 'tools-cache'
New-Item -ItemType Directory -Path $cacheDirectory -Force | Out-Null
$archivePath = Join-Path $cacheDirectory $assetName
if (-not (Test-Path -LiteralPath $archivePath)) { Invoke-WebRequest -Uri $asset.browser_download_url -OutFile $archivePath }
if ((Get-FileHash -LiteralPath $archivePath -Algorithm SHA256).Hash -ine $expectedArchiveHash) { throw 'El SHA-256 de GitHub CLI no coincide con la publicacion oficial.' }
$cliDirectory = Join-Path $cacheDirectory ('gh-' + $GitHubCliVersion)
Expand-Archive -LiteralPath $archivePath -DestinationPath $cliDirectory -Force
$cliExecutables = @(Get-ChildItem -LiteralPath $cliDirectory -Filter gh.exe -File -Recurse)
if ($cliExecutables.Count -ne 1) { throw 'El paquete oficial no contiene un unico gh.exe.' }
$licensePath = Join-Path $cacheDirectory ('gh-' + $GitHubCliVersion + '-LICENSE.txt')
Invoke-WebRequest -Uri "https://raw.githubusercontent.com/cli/cli/v$GitHubCliVersion/LICENSE" -OutFile $licensePath

New-Item -ItemType Directory -Path $kitDirectory -Force | Out-Null
$toolsDirectory = Join-Path $kitDirectory 'herramientas'
New-Item -ItemType Directory -Path $toolsDirectory -Force | Out-Null
Copy-Item -LiteralPath $setup -Destination (Join-Path $kitDirectory '1-Instalar-GallineroDesk.msi')
foreach ($file in @('2-Configurar-actualizaciones.cmd','3-Comprobar-equipo.cmd','configurar-actualizaciones.ps1','LEEME.txt')) {
    Copy-Item -LiteralPath (Join-Path $projectRoot ('installer\other-pc\' + $file)) -Destination (Join-Path $kitDirectory $file)
}
Copy-Item -LiteralPath $cliExecutables[0].FullName -Destination (Join-Path $toolsDirectory 'gh.exe')
Copy-Item -LiteralPath $licensePath -Destination (Join-Path $toolsDirectory 'GitHub-CLI-LICENSE.txt')
$manifest = [ordered]@{
    version = $version
    repository = 'jesusrc20/gallinerodesk'
    githubRelease = "https://github.com/jesusrc20/gallinerodesk/releases/tag/v$version"
    applicationSha256 = (Get-FileHash -LiteralPath $program -Algorithm SHA256).Hash
    installerSha256 = (Get-FileHash -LiteralPath $setup -Algorithm SHA256).Hash
    githubCliVersion = $GitHubCliVersion
    githubCliSha256 = (Get-FileHash -LiteralPath (Join-Path $toolsDirectory 'gh.exe') -Algorithm SHA256).Hash
    githubCliSource = $release.html_url
    githubCliArchiveSha256 = $expectedArchiveHash
}
$manifest | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $kitDirectory 'paquete.json') -Encoding UTF8
Compress-Archive -LiteralPath $kitDirectory -DestinationPath $zipPath -CompressionLevel Optimal
$zipHash = (Get-FileHash -LiteralPath $zipPath -Algorithm SHA256).Hash
Set-Content -LiteralPath ($zipPath + '.sha256') -Value ($zipHash + '  ' + (Split-Path -Leaf $zipPath)) -Encoding ASCII
Write-Output ("Kit: " + $zipPath)
Write-Output ("SHA-256: " + $zipHash)
