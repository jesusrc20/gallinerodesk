@echo off
title GallineroDesk - Vincular actualizaciones
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0configurar-actualizaciones.ps1"
echo.
pause
