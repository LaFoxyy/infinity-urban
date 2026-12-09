@echo off
title Consultar integracao PriceLabs
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\Consultar-PriceLabs.ps1"
echo.
pause
