$ErrorActionPreference = 'Stop'
$projectRoot = Split-Path -Parent $PSScriptRoot
$portableExe = Join-Path $projectRoot 'dist\GallineroDesk-Portable-x64\GallineroDesk.exe'
$payloadDirectory = Join-Path $PSScriptRoot 'payload'
$outputDirectory = Join-Path $projectRoot 'dist'
$setupPath = Join-Path $outputDirectory 'GallineroDesk-Setup-x64.exe'
$sedPath = Join-Path $PSScriptRoot 'GallineroDesk-Setup.generated.sed'

if (-not (Test-Path -LiteralPath $portableExe)) {
    throw "Publica primero GallineroDesk.exe en $portableExe"
}

$version = (Get-Item -LiteralPath $portableExe).VersionInfo.FileVersion
New-Item -ItemType Directory -Path $payloadDirectory -Force | Out-Null
New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
Copy-Item -LiteralPath $portableExe -Destination (Join-Path $payloadDirectory 'GallineroDesk.exe') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'install.cmd') -Destination (Join-Path $payloadDirectory 'install.cmd') -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'uninstall.cmd') -Destination (Join-Path $payloadDirectory 'uninstall.cmd') -Force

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
InstallPrompt=Instalar GallineroDesk $version para este usuario?
DisplayLicense=
FinishMessage=GallineroDesk se instalo correctamente.
TargetName=$setupPath
FriendlyName=GallineroDesk $version
AppLaunched=install.cmd
PostInstallCmd=<None>
AdminQuietInstCmd=
UserQuietInstCmd=install.cmd
SourceFiles=SourceFiles

[SourceFiles]
SourceFiles0=$payloadForSed

[SourceFiles0]
%FILE0%=
%FILE1%=
%FILE2%=

[Strings]
FILE0="GallineroDesk.exe"
FILE1="install.cmd"
FILE2="uninstall.cmd"
"@

Set-Content -LiteralPath $sedPath -Value $sed -Encoding ASCII
$iexpress = Join-Path $env:SystemRoot 'System32\iexpress.exe'
if (-not (Test-Path -LiteralPath $iexpress)) {
    throw 'IExpress no está disponible en esta instalación de Windows.'
}
$process = Start-Process -FilePath $iexpress -ArgumentList @('/N', $sedPath) -WindowStyle Hidden -PassThru -Wait
if ($process.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $setupPath)) {
    throw "IExpress no pudo crear $setupPath"
}
Get-Item -LiteralPath $setupPath
