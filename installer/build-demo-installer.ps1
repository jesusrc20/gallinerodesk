$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$portableExe = Join-Path $projectRoot 'dist\GallineroDesk-Demo-x64\GallineroDesk-Demo.exe'
$payloadDirectory = Join-Path $PSScriptRoot 'payload-demo'
$setupPath = Join-Path $projectRoot 'dist\GallineroDesk-Demo-Setup-x64.exe'
$sedPath = Join-Path $PSScriptRoot 'GallineroDesk-Demo-Setup.generated.sed'

if (-not (Test-Path -LiteralPath $portableExe)) {
    throw "Publica primero GallineroDesk-Demo.exe en $portableExe"
}
$version = (Get-Item -LiteralPath $portableExe).VersionInfo.FileVersion
New-Item -ItemType Directory -Path $payloadDirectory -Force | Out-Null
Copy-Item -LiteralPath $portableExe -Destination (Join-Path $payloadDirectory 'GallineroDesk-Demo.exe') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'install-demo.ps1') -Destination (Join-Path $payloadDirectory 'install-demo.ps1') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'uninstall-demo.ps1') -Destination (Join-Path $payloadDirectory 'uninstall-demo.ps1') -Force

$payloadForSed = $payloadDirectory + '\'
$sed = @"
[Version]
Class=IEXPRESS
SEDVersion=3

[Options]
PackagePurpose=InstallApp
ShowInstallProgramWindow=0
HideExtractAnimation=1
UseLongFileName=1
InsideCompressed=0
CAB_FixedSize=0
CAB_ResvCodeSigning=0
RebootMode=N
InstallPrompt=Instalar GallineroDesk Demo $version para este usuario?
DisplayLicense=
FinishMessage=GallineroDesk Demo se instalo. Busca el acceso directo GallineroDesk Demo.
TargetName=$setupPath
FriendlyName=GallineroDesk Demo $version
AppLaunched=powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File install-demo.ps1
PostInstallCmd=<None>
AdminQuietInstCmd=
UserQuietInstCmd=powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File install-demo.ps1
SourceFiles=SourceFiles

[SourceFiles]
SourceFiles0=$payloadForSed

[SourceFiles0]
%FILE0%=
%FILE1%=
%FILE2%=

[Strings]
FILE0="GallineroDesk-Demo.exe"
FILE1="install-demo.ps1"
FILE2="uninstall-demo.ps1"
"@
Set-Content -LiteralPath $sedPath -Value $sed -Encoding ASCII
$iexpress = Join-Path $env:SystemRoot 'System32\iexpress.exe'
if (-not (Test-Path -LiteralPath $iexpress)) { throw 'IExpress no esta disponible.' }
$startedAt = Get-Date
$process = Start-Process -FilePath $iexpress -ArgumentList @('/N', $sedPath) -WindowStyle Hidden -PassThru -Wait
if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $setupPath)) {
    throw "IExpress no pudo crear $setupPath"
}
$setup = Get-Item -LiteralPath $setupPath
if ($setup.Length -lt 1MB -or $setup.LastWriteTime -lt $startedAt.AddSeconds(-2)) {
    throw 'El instalador generado no tiene el tamano o la fecha esperados.'
}
$setup
