$ErrorActionPreference = 'Stop'

try {
    $installDirectory = Join-Path $env:LOCALAPPDATA 'Programs\GallineroDesk-Demo'
    $installedExe = Join-Path $installDirectory 'GallineroDesk-Demo.exe'
    $uninstaller = Join-Path $installDirectory 'uninstall-demo.ps1'
    $registryKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\GallineroDesk-Demo'

    $running = Get-Process -Name 'GallineroDesk-Demo' -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -eq $installedExe }
    if ($running) {
        throw 'Cierra GallineroDesk Demo antes de instalar o actualizar esta version.'
    }

    New-Item -ItemType Directory -Path $installDirectory -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'GallineroDesk-Demo.exe') -Destination $installedExe -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'uninstall-demo.ps1') -Destination $uninstaller -Force

    $shell = New-Object -ComObject WScript.Shell
    $desktop = [Environment]::GetFolderPath('DesktopDirectory')
    $startMenu = Join-Path ([Environment]::GetFolderPath('StartMenu')) 'Programs'
    foreach ($shortcutDirectory in @($desktop, $startMenu)) {
        $shortcut = $shell.CreateShortcut((Join-Path $shortcutDirectory 'GallineroDesk Demo.lnk'))
        $shortcut.TargetPath = $installedExe
        $shortcut.WorkingDirectory = $installDirectory
        $shortcut.Description = 'GallineroDesk Demo - prueba sin otra computadora'
        $shortcut.IconLocation = $installedExe + ',0'
        $shortcut.Save()
    }

    New-Item -Path $registryKey -Force | Out-Null
    $properties = @{
        DisplayName = 'GallineroDesk Demo'
        DisplayVersion = (Get-Item -LiteralPath $installedExe).VersionInfo.FileVersion
        Publisher = 'GallineroDesk'
        DisplayIcon = $installedExe
        InstallLocation = $installDirectory
        UninstallString = 'powershell.exe -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + $uninstaller + '"'
    }
    foreach ($property in $properties.GetEnumerator()) {
        New-ItemProperty -Path $registryKey -Name $property.Key -Value $property.Value -PropertyType String -Force | Out-Null
    }
    New-ItemProperty -Path $registryKey -Name NoModify -Value 1 -PropertyType DWord -Force | Out-Null
    New-ItemProperty -Path $registryKey -Name NoRepair -Value 1 -PropertyType DWord -Force | Out-Null

    # This is the interactive application that the user has just installed.
    Start-Process -FilePath $installedExe
    exit 0
}
catch {
    Add-Type -AssemblyName System.Windows.Forms
    [System.Windows.Forms.MessageBox]::Show($_.Exception.Message, 'No se pudo instalar GallineroDesk Demo') | Out-Null
    exit 1
}
