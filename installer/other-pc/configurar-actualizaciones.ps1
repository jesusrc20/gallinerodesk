[CmdletBinding()]
param([switch]$CheckOnly)
$ErrorActionPreference = 'Stop'
$repository = 'jesusrc20/gallinerodesk'
$dataDirectory = Join-Path $env:LOCALAPPDATA 'GallineroDesk'
$credentialPath = Join-Path $dataDirectory 'github-updates.bin'
$installedExe = Join-Path $env:LOCALAPPDATA 'Programs\GallineroDesk\GallineroDesk.exe'
$gh = Join-Path $PSScriptRoot 'herramientas\gh.exe'
$entropy = [Text.Encoding]::UTF8.GetBytes('GallineroDesk.GitHubUpdates.v1')
Add-Type -AssemblyName System.Security

function Get-SavedSession {
    if (-not (Test-Path -LiteralPath $credentialPath)) { return $null }
    try {
        $plain = [Security.Cryptography.ProtectedData]::Unprotect([IO.File]::ReadAllBytes($credentialPath), $entropy, [Security.Cryptography.DataProtectionScope]::CurrentUser)
        try { return [Text.Encoding]::UTF8.GetString($plain) }
        finally { [Array]::Clear($plain, 0, $plain.Length) }
    }
    catch { return $null }
}

function Get-LatestRelease([string]$AccessToken) {
    if ([string]::IsNullOrWhiteSpace($AccessToken)) { throw 'Primero ejecuta 2-Configurar-actualizaciones.cmd para vincular GitHub.' }
    $headers = @{Authorization=('Bearer ' + $AccessToken);Accept='application/vnd.github+json';'User-Agent'='GallineroDesk-OtherPC-Kit';'X-GitHub-Api-Version'='2026-03-10'}
    try { return Invoke-RestMethod -Uri "https://api.github.com/repos/$repository/releases/latest" -Headers $headers -TimeoutSec 30 }
    catch { throw 'No se pudo acceder al repositorio privado. Comprueba Internet y usa jesusrc20 o una cuenta con acceso a gallinerodesk.' }
}

try {
    Write-Host 'GallineroDesk - Preparar actualizaciones en esta PC' -ForegroundColor Cyan
    Write-Host ''
    if (-not [Environment]::Is64BitOperatingSystem) { throw 'Se requiere Windows de 64 bits.' }
    if (-not (Test-Path -LiteralPath $installedExe)) { throw 'Primero ejecuta 1-Instalar-GallineroDesk.msi desde el paquete extraido.' }
    $installedVersion = (Get-Item -LiteralPath $installedExe).VersionInfo.FileVersion
    if ([Version]$installedVersion -lt [Version]'0.10.0.0') { throw 'La instalacion es anterior a 0.10.0. Ejecuta primero el instalador incluido.' }
    $token = Get-SavedSession
    $release = $null
    if ($token) {
        try { $release = Get-LatestRelease $token }
        catch { if ($CheckOnly) { throw }; $token = $null }
    }
    if (-not $token) {
        if ($CheckOnly) { throw 'Esta PC aun no tiene GitHub vinculado. Ejecuta 2-Configurar-actualizaciones.cmd.' }
        if (-not (Test-Path -LiteralPath $gh)) { throw 'Falta herramientas\gh.exe. Extrae todo el ZIP en una carpeta antes de continuar.' }
        $manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'paquete.json') -Raw | ConvertFrom-Json
        if ((Get-FileHash -LiteralPath $gh -Algorithm SHA256).Hash -ine $manifest.githubCliSha256) { throw 'GitHub CLI no coincide con el paquete. Descarga otra vez el ZIP completo.' }
        Write-Host 'Se abrira el navegador para iniciar sesion en GitHub.'
        Write-Host 'Usa jesusrc20 o una cuenta con acceso al repositorio privado gallinerodesk.'
        Write-Host 'Si aparece un codigo, introducelo en la pagina que indique GitHub.'
        Write-Host ''
        & $gh auth login --hostname github.com --git-protocol https --web --skip-ssh-key
        if ($LASTEXITCODE -ne 0) { throw 'No se completo el inicio de sesion. Puedes ejecutar de nuevo este paso.' }
        $token = (& $gh auth token --hostname github.com 2>$null | Out-String).Trim()
        if ($LASTEXITCODE -ne 0 -or -not $token) { throw 'GitHub no devolvio una sesion valida.' }
        $release = Get-LatestRelease $token
        $bytes = [Text.Encoding]::UTF8.GetBytes($token)
        try { $protected = [Security.Cryptography.ProtectedData]::Protect($bytes, $entropy, [Security.Cryptography.DataProtectionScope]::CurrentUser) }
        finally { [Array]::Clear($bytes, 0, $bytes.Length) }
        New-Item -ItemType Directory -Path $dataDirectory -Force | Out-Null
        [IO.File]::WriteAllBytes(($credentialPath + '.tmp'), $protected)
        Move-Item -LiteralPath ($credentialPath + '.tmp') -Destination $credentialPath -Force
    }
    $token = $null
    Write-Host ('OK - Windows de 64 bits. Version instalada: ' + $installedVersion) -ForegroundColor Green
    Write-Host ('OK - Acceso a GitHub confirmado. Ultima version estable: ' + $release.tag_name) -ForegroundColor Green
    Write-Host 'OK - Sesion de actualizaciones protegida para este usuario de Windows.' -ForegroundColor Green
    $settingsPath = Join-Path $dataDirectory 'settings.json'
    if (Test-Path -LiteralPath $settingsPath) {
        $settings = Get-Content -LiteralPath $settingsPath -Raw | ConvertFrom-Json
        if ($settings.PSObject.Properties.Name -contains 'automaticUpdates' -and -not $settings.automaticUpdates) {
            Write-Host 'Activa Mantener GallineroDesk actualizado automaticamente en GallineroDesk Pro.' -ForegroundColor Yellow
        }
        if ($settings.updateManifestUrl) { Write-Host 'Hay un canal personalizado. Dejalo vacio para usar las versiones de GitHub.' -ForegroundColor Yellow }
    }
    Write-Host ''
    Write-Host 'Abre GallineroDesk > GallineroDesk Pro > Buscar actualizaciones.'
    Write-Host 'Debe aparecer: GallineroDesk esta actualizado, o la descarga de una nueva version.'
    Write-Host ''
    Write-Host 'IPv4 de esta PC para una conexion en la misma red:'
    [Net.NetworkInformation.NetworkInterface]::GetAllNetworkInterfaces() |
        Where-Object { $_.OperationalStatus -eq [Net.NetworkInformation.OperationalStatus]::Up -and $_.NetworkInterfaceType -ne [Net.NetworkInformation.NetworkInterfaceType]::Loopback } |
        ForEach-Object { $_.GetIPProperties().UnicastAddresses } |
        Where-Object { $_.Address.AddressFamily -eq [Net.Sockets.AddressFamily]::InterNetwork -and -not $_.Address.ToString().StartsWith('169.254.') } |
        ForEach-Object { Write-Host ('  ' + $_.Address.ToString()) }
    Write-Host 'El codigo de equipo se consulta en Mi equipo. Cada PC tendra uno distinto.'
    exit 0
}
catch {
    Write-Host ''
    Write-Host ('No se completo la comprobacion: ' + $_.Exception.Message) -ForegroundColor Red
    exit 1
}
