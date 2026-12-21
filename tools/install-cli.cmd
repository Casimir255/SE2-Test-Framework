@echo off
rem Installs or updates the se2test global tool (double-click friendly).
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-cli.ps1"
if errorlevel 1 pause
