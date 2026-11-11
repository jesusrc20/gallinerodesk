[CmdletBinding()]
param([switch]$SkipBuild, [string]$NotesFile)

$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$repository = 'jesusrc20/gallinerodesk'
$api = "https://api.github.com/repos/$repository"
$env:GIT_TERMINAL_PROMPT = '0'
$env:GCM_INTERACTIVE = 'Never'
$env:GCM_GUI_PROMPT = '0'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

[xml]$project = Get-Content -LiteralPath (Join-Path $projectRoot 'src\ReaRemote\ReaRemote.csproj') -Raw
$version = [string]$project.Project.PropertyGroup[0].Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'La publicación estable requiere una versión X.Y.Z en ReaRemote.csproj.' }
$tag = "v$version"
$commit = (& git -C $projectRoot rev-parse HEAD).Trim()
if ($LASTEXITCODE -ne 0) { throw 'No se pudo leer el commit.' }
if (& git -C $projectRoot status --porcelain) { throw 'Guarda y sube los cambios antes de publicar una versión.' }
$remoteHead = & git -C $projectRoot ls-remote origin refs/heads/main
if ($LASTEXITCODE -ne 0 -or $remoteHead -notmatch "^$commit\s") { throw 'El commit local debe coincidir con main en GitHub antes de publicar.' }

if (-not $SkipBuild) {
    $dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source
    if (-not $dotnet) { $dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe' }
    if (-not (Test-Path -LiteralPath $dotnet)) { throw 'Instala el SDK de .NET 8 para publicar.' }
    $env:DOTNET_ROOT = Split-Path -Parent $dotnet
    & $dotnet build (Join-Path $projectRoot 'ReaRemote.sln') -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Falló la compilación.' }
    foreach ($suite in @('--updates', '--demo')) {
        & $dotnet run --project (Join-Path $projectRoot 'tools\ReaRemote.Smoke\ReaRemote.Smoke.csproj') -c Release --no-build -- $suite
        if ($LASTEXITCODE -ne 0) { throw "Falló la prueba $suite." }
    }
    & $dotnet publish (Join-Path $projectRoot 'src\ReaRemote\ReaRemote.csproj') -c Release -r win-x64 --self-contained true -p:DemoBuild=false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -o (Join-Path $projectRoot 'dist\GallineroDesk-Portable-x64')
    if ($LASTEXITCODE -ne 0) { throw 'Falló la publicación del ejecutable.' }
}

$executable = Join-Path $projectRoot 'dist\GallineroDesk-Portable-x64\GallineroDesk.exe'
if (-not (Test-Path -LiteralPath $executable)) { throw 'No existe el ejecutable portátil.' }
if ([Version](Get-Item -LiteralPath $executable).VersionInfo.FileVersion -ne [Version]"$version.0") { throw 'La versión del ejecutable no coincide con el proyecto.' }
$hash = (Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash
$checksums = Join-Path (Split-Path -Parent $executable) 'SHA256SUMS.txt'
Set-Content -LiteralPath $checksums -Value "$hash  GallineroDesk.exe" -Encoding ASCII

# Reuse the current user's authenticated session. Never print, embed, or commit a token.
$token = $env:GH_TOKEN
if (-not $token) { $token = $env:GITHUB_TOKEN }
if (-not $token) {
    $credential = "protocol=https`nhost=github.com`npath=$repository.git`n`n" | & git credential fill 2>$null
    if ($LASTEXITCODE -eq 0) {
        $passwordLine = $credential | Where-Object { $_.StartsWith('password=') } | Select-Object -First 1
        if ($passwordLine) { $token = $passwordLine.Substring(9) }
    }
}
if (-not $token) { throw 'No hay una sesión de GitHub autenticada para publicar.' }
$headers = @{
    Authorization = "Bearer $token"
    Accept = 'application/vnd.github+json'
    'User-Agent' = "GallineroDesk-Publisher/$version"
    'X-GitHub-Api-Version' = '2026-03-10'
}
$notes = if ($NotesFile) { Get-Content -LiteralPath $NotesFile -Raw } else {
    "GallineroDesk $version para Windows x64.`n`nEjecutable normal autocontenido. Las instalaciones con actualización automática reciben esta versión desde GitHub, verifican SHA-256 y la aplican cuando el equipo está libre.`n`nCommit: $commit`nSHA-256: $hash"
}
$body = @{ tag_name = $tag; target_commitish = $commit; name = "GallineroDesk $version"; body = $notes; draft = $true; prerelease = $false } | ConvertTo-Json
$release = Invoke-RestMethod -Method Post -Uri "$api/releases" -Headers $headers -ContentType 'application/json' -Body $body
$uploadBase = $release.upload_url -replace '\{.*$', ''
$asset = Invoke-RestMethod -Method Post -Uri ($uploadBase + '?name=GallineroDesk.exe') -Headers $headers -ContentType 'application/octet-stream' -InFile $executable
if ($asset.state -ne 'uploaded' -or $asset.digest -ine "sha256:$hash") { throw 'GitHub no confirmó el SHA-256 del ejecutable; la versión se conserva como borrador.' }
$null = Invoke-RestMethod -Method Post -Uri ($uploadBase + '?name=SHA256SUMS.txt') -Headers $headers -ContentType 'text/plain' -InFile $checksums
$manifestPath = Join-Path (Split-Path -Parent $executable) 'update-manifest.json'
@{ version = $version; url = $asset.url; sha256 = $hash } | ConvertTo-Json | Set-Content -LiteralPath $manifestPath -Encoding UTF8
$null = Invoke-RestMethod -Method Post -Uri ($uploadBase + '?name=update-manifest.json') -Headers $headers -ContentType 'application/json' -InFile $manifestPath
$published = Invoke-RestMethod -Method Patch -Uri "$api/releases/$($release.id)" -Headers $headers -ContentType 'application/json' -Body (@{ draft = $false; make_latest = 'true' } | ConvertTo-Json)
Write-Output ("Publicado: " + $published.html_url)
Write-Output ("SHA-256: " + $hash)
