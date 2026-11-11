@echo off
setlocal
set "INSTALL_DIR=%LOCALAPPDATA%\Programs\GallineroDesk"
set "START_MENU=%APPDATA%\Microsoft\Windows\Start Menu\Programs"

if not exist "%INSTALL_DIR%" mkdir "%INSTALL_DIR%"
copy /y "%~dp0GallineroDesk.exe" "%INSTALL_DIR%\GallineroDesk.exe" >nul
copy /y "%~dp0uninstall.cmd" "%INSTALL_DIR%\uninstall.cmd" >nul

powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "$w=New-Object -ComObject WScript.Shell; $s=$w.CreateShortcut([Environment]::GetFolderPath('Desktop')+'\GallineroDesk.lnk'); $s.TargetPath='%INSTALL_DIR%\GallineroDesk.exe'; $s.WorkingDirectory='%INSTALL_DIR%'; $s.Description='Asistencia remota segura GallineroDesk'; $s.Save(); $m=$w.CreateShortcut('%START_MENU%\GallineroDesk.lnk'); $m.TargetPath='%INSTALL_DIR%\GallineroDesk.exe'; $m.WorkingDirectory='%INSTALL_DIR%'; $m.Description='Asistencia remota segura GallineroDesk'; $m.Save()"

reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\GallineroDesk" /v DisplayName /t REG_SZ /d "GallineroDesk" /f >nul
for /f "delims=" %%V in ('powershell.exe -NoProfile -Command "(Get-Item -LiteralPath (Join-Path $env:LOCALAPPDATA 'Programs\GallineroDesk\GallineroDesk.exe')).VersionInfo.FileVersion"') do set "APP_VERSION=%%V"
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\GallineroDesk" /v DisplayVersion /t REG_SZ /d "%APP_VERSION%" /f >nul
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\GallineroDesk" /v Publisher /t REG_SZ /d "GallineroDesk" /f >nul
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\GallineroDesk" /v DisplayIcon /t REG_SZ /d "%INSTALL_DIR%\GallineroDesk.exe" /f >nul
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\GallineroDesk" /v UninstallString /t REG_SZ /d "\"%INSTALL_DIR%\uninstall.cmd\"" /f >nul

start "" "%INSTALL_DIR%\GallineroDesk.exe"
endlocal
exit /b 0
