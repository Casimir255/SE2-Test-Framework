@echo off
rem Installs or updates the se2test-mcp global tool (double-click friendly).
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0install-mcp.ps1"
if errorlevel 1 pause
