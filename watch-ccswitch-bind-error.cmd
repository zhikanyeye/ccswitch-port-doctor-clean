@echo off
set SCRIPT_DIR=%~dp0
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%SCRIPT_DIR%tools\ccswitch-port-doctor.ps1" -Fix -Watch -RestartCcSwitch -RestartProxy
pause
