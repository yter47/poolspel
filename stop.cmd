@echo off
rem Dubbelklicka for att stoppa PoolSpel.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0start.ps1" -Stop
pause
