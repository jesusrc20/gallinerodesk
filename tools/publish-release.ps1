[CmdletBinding()]
param([switch]$SkipBuild, [switch]$PublishLegacyBridge, [string]$NotesFile)
$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$env:GIT_TERMINAL_PROMPT = '0'
$env:GCM_INTERACTIVE = 'Never'
$env:GCM_GUI_PROMPT = '0'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$sourceRepository = 'jesusrc20/gallinerodesk'
$publicRepository = 'jesusrc20/gallinerodesk-updates'
[xml]$project = Get-Content -LiteralPath (Join-Path $projectRoot 'src\ReaRemote\ReaRemote.csproj') -Raw
$version = [string]$project.Project.PropertyGroup[0].Version
if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'La version estable debe tener formato X.Y.Z.' }
$commit = (& git -C $projectRoot rev-parse HEAD).Trim()
if ((& git -C $projectRoot status --porcelain --untracked-files=no) -or
    (& git -C $projectRoot ls-files --others --exclude-standard src tools installer)) {
    throw 'Guarda y sube los cambios del codigo antes de publicar.'
}
$remoteHead = & git -C $projectRoot ls-remote origin refs/heads/main
if ($LASTEXITCODE -ne 0 -or $remoteHead -notmatch "^$commit\s") { throw 'El commit local debe coincidir con main del repositorio fuente.' }

if (-not $SkipBuild) {
    $dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet10\dotnet.exe'
    if (-not (Test-Path -LiteralPath $dotnet)) { $dotnet = (Get-Command dotnet -ErrorAction SilentlyContinue).Source }
    if (-not $dotnet) { $dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe' }
    $env:DOTNET_ROOT = Split-Path -Parent $dotnet
    & $dotnet build (Join-Path $projectRoot 'ReaRemote.sln') -c Release
    if ($LASTEXITCODE -ne 0) { throw 'Fallo la compilacion.' }
    & $dotnet run --project (Join-Path $projectRoot 'tools\ReaRemote.Smoke\ReaRemote.Smoke.csproj') -c Release --no-build -- --install-video
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo preparar el motor oficial para sus pruebas.' }
    foreach ($suite in @('--local-code','--local-bridge','--network-workspace','--password-auth','--identity-trust','--updates','--demo','--collaboration','--native-video')) {
        & $dotnet run --project (Join-Path $projectRoot 'tools\ReaRemote.Smoke\ReaRemote.Smoke.csproj') -c Release --no-build -- $suite
        if ($LASTEXITCODE -ne 0) { throw "Fallo la prueba $suite." }
    }
    & $dotnet publish (Join-Path $projectRoot 'src\ReaRemote\ReaRemote.csproj') -c Release -r win-x64 --self-contained true -p:DemoBuild=false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:PublishTrimmed=false -o (Join-Path $projectRoot 'dist\GallineroDesk-Portable-x64')
    if ($LASTEXITCODE -ne 0) { throw 'Fallo la publicacion del ejecutable.' }
    & (Join-Path $PSScriptRoot 'build-other-pc-kit.ps1')
    if (-not $?) { throw 'Fallo la creacion del MSI o kit.' }
}
$outputRoot = Join-Path $projectRoot 'dist'
$executable = Join-Path $outputRoot 'GallineroDesk-Portable-x64\GallineroDesk.exe'
$msi = Join-Path $outputRoot 'GallineroDesk-Setup-x64.msi'
$zip = Join-Path $outputRoot "GallineroDesk-Otra-PC-$version-x64.zip"
$files = @($executable,$msi,$zip,($zip + '.sha256'))
foreach ($file in $files) { if (-not (Test-Path -LiteralPath $file)) { throw "Falta el paquete $file." } }
if ([Version](Get-Item -LiteralPath $executable).VersionInfo.FileVersion -ne [Version]"$version.0") { throw 'El EXE no coincide con la version del proyecto.' }
$hash = (Get-FileHash -LiteralPath $executable -Algorithm SHA256).Hash
$checksums = Join-Path $outputRoot 'GallineroDesk-Portable-x64\SHA256SUMS.txt'
$lines = foreach ($file in @($executable,$msi,$zip)) { (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash + '  ' + (Split-Path -Leaf $file) }
Set-Content -LiteralPath $checksums -Value $lines -Encoding ASCII
$files += $checksums
$manifestPath = Join-Path $outputRoot 'GallineroDesk-Portable-x64\update-manifest.json'
$manifest = [ordered]@{version=$version;url="https://github.com/$publicRepository/releases/download/v$version/GallineroDesk.exe";sha256=$hash} | ConvertTo-Json
[IO.File]::WriteAllText($manifestPath, $manifest, [Text.UTF8Encoding]::new($false))

# Only the publisher authenticates. No token or source tree is copied to the public repository.
$token = $env:GH_TOKEN
if (-not $token) { $token = $env:GITHUB_TOKEN }
if (-not $token) {
    $credential = "protocol=https`nhost=github.com`npath=$sourceRepository.git`n`n" | & git credential fill 2>$null
    $line = $credential | Where-Object { $_.StartsWith('password=') } | Select-Object -First 1
    if ($LASTEXITCODE -eq 0 -and $line) { $token = $line.Substring(9) }
}
if (-not $token) { throw 'Falta la sesion del autor para publicar en GitHub.' }
$headers = @{Authorization="Bearer $token";Accept='application/vnd.github+json';'User-Agent'="GallineroDesk-Publisher/$version";'X-GitHub-Api-Version'='2026-03-10'}
$source = Invoke-RestMethod -Uri "https://api.github.com/repos/$sourceRepository" -Headers $headers
$public = Invoke-RestMethod -Uri "https://api.github.com/repos/$publicRepository" -Headers $headers
if ($source.private -or $public.private) { throw 'Por indicacion del propietario, el repositorio fuente y el canal de actualizaciones deben ser publicos.' }
$notes = if ($NotesFile) { Get-Content -LiteralPath $NotesFile -Raw } else {
    "GallineroDesk $version para Windows x64.`n`nConexion por codigo en la red local, con autorizacion. Actualizaciones automaticas sin cuentas. No se ofrece conexion por Internet en esta version.`n`nDescarga el MSI o el kit, instala y abre el programa en ambos equipos. Escribe el codigo del otro equipo y pulsa Conectar.`n`nNo requiere .NET, Git ni GitHub CLI. El codigo fuente es publico por indicacion del propietario.`n`nOrigen del ejecutable: commit $commit. SHA-256: $hash"
}

function Publish-Packages([string]$Repository, [bool]$IsPublic) {
    $api = "https://api.github.com/repos/$Repository"
    $release = $null
    try { $release = Invoke-RestMethod -Uri "$api/releases/tags/v$version" -Headers $headers }
    catch { if ([int]$_.Exception.Response.StatusCode -ne 404) { throw } }
    if (-not $release) {
        $target = if ($IsPublic) { $public.default_branch } else { $commit }
        $body = if ($IsPublic) { $notes } else { "Version puente hacia el canal publico sin inicio de sesion.`n`nDescargas: https://github.com/$publicRepository/releases/tag/v$version`n`n" + $notes }
        $release = Invoke-RestMethod -Method Post -Uri "$api/releases" -Headers $headers -ContentType 'application/json' -Body (@{tag_name="v$version";target_commitish=$target;name="GallineroDesk $version";body=$body;draft=$true;prerelease=$false} | ConvertTo-Json)
    }
    $upload = $release.upload_url -replace '\{.*$', ''
    $selectedFiles = if ($IsPublic) { $files + @($manifestPath) } else { @($executable,$manifestPath) }
    foreach ($file in $selectedFiles) {
        $name = Split-Path -Leaf $file
        $digest = 'sha256:' + (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
        $existing = $release.assets | Where-Object { $_.name -eq $name } | Select-Object -First 1
        if ($existing) {
            if ($existing.digest -ine $digest) { throw "Ya existe otro archivo $name en $Repository. Publica una version nueva." }
            continue
        }
        if (-not $release.draft) { throw 'Una publicacion estable no se modifica; incrementa la version.' }
        $asset = Invoke-RestMethod -Method Post -Uri ($upload + '?name=' + [Uri]::EscapeDataString($name)) -Headers $headers -ContentType 'application/octet-stream' -InFile $file
        if ($asset.state -ne 'uploaded' -or $asset.digest -ine $digest) { throw "GitHub no confirmo el archivo $name; se conserva el borrador." }
        Write-Output ("Subido y verificado: $Repository / $name")
    }
    if ($release.draft) {
        $null = Invoke-RestMethod -Method Patch -Uri "$api/releases/$($release.id)" -Headers $headers -ContentType 'application/json' -Body (@{draft=$false;make_latest='true'} | ConvertTo-Json)
    }
    Write-Output ("Publicado: https://github.com/$Repository/releases/tag/v$version")
}

Publish-Packages $publicRepository $true
if ($PublishLegacyBridge) { Publish-Packages $sourceRepository $false }
