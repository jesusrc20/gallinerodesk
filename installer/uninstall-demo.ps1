$ErrorActionPreference = 'Stop'

try {
    $expectedDirectory = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Programs\GallineroDesk-Demo'))
    $actualDirectory = [IO.Path]::GetFullPath($PSScriptRoot)
    if (-not [string]::Equals($expectedDirectory, $actualDirectory, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'El desinstalador solo puede ejecutarse desde la carpeta de instalacion de GallineroDesk Demo.'
    }

    $installedExe = Join-Path $actualDirectory 'GallineroDesk-Demo.exe'
    Get-Process -Name 'GallineroDesk-Demo' -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq $installedExe } |
        Stop-Process -Force

    $desktopShortcut = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'GallineroDesk Demo.lnk'
    $menuShortcut = Join-Path ([Environment]::GetFolderPath('StartMenu')) 'Programs\GallineroDesk Demo.lnk'
    foreach ($file in @($desktopShortcut, $menuShortcut, $installedExe, (Join-Path $actualDirectory 'uninstall-demo.ps1'))) {
        if (Test-Path -LiteralPath $file) { Remove-Item -LiteralPath $file -Force }
    }

    $registryKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\GallineroDesk-Demo'
    if (Test-Path -LiteralPath $registryKey) { Remove-Item -LiteralPath $registryKey -Force }
    # No recursive removal: preserve any extra files the user may have saved here.
    if ((Get-ChildItem -LiteralPath $actualDirectory -Force | Measure-Object).Count -eq 0) {
        Remove-Item -LiteralPath $actualDirectory -Force
    }
}
catch {
    Add-Type -AssemblyName System.Windows.Forms
    [System.Windows.Forms.MessageBox]::Show($_.Exception.Message, 'No se pudo desinstalar GallineroDesk Demo') | Out-Null
    exit 1
}
