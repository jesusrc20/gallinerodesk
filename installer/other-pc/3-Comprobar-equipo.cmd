@echo off
title GallineroDesk - Comprobar equipo
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0configurar-actualizaciones.ps1" -CheckOnly
echo.
pause
