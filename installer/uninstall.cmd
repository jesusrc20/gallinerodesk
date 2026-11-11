@echo off
setlocal
set "INSTALL_DIR=%LOCALAPPDATA%\Programs\GallineroDesk"
set "START_MENU=%APPDATA%\Microsoft\Windows\Start Menu\Programs"

taskkill /IM GallineroDesk.exe /F >nul 2>&1
del /q "%USERPROFILE%\Desktop\GallineroDesk.lnk" >nul 2>&1
del /q "%START_MENU%\GallineroDesk.lnk" >nul 2>&1
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v GallineroDesk /f >nul 2>&1
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\GallineroDesk" /f >nul 2>&1

start "" cmd.exe /c "timeout /t 2 /nobreak >nul & rmdir /s /q \"%INSTALL_DIR%\""
endlocal
exit /b 0
