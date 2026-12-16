@echo off
rem The Loom of Recollection - uninstall. Removes BepInEx\plugins\Godhome only; saves, BepInEx and other mods are kept.
setlocal
rem Use Windows PowerShell's own modules even when launched from PowerShell 7 (Get-FileHash).
set "PSModulePath=%SystemRoot%\System32\WindowsPowerShell\v1.0\Modules"
if not exist "%~dp0install.ps1" goto notextracted
set "PS=%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe"
if not exist "%PS%" set "PS=powershell"
"%PS%" -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" -Uninstall %*
echo.
pause
exit /b

:notextracted
echo.
echo Please extract the WHOLE zip to a folder first, then double-click uninstall.bat there.
echo.
pause
exit /b 1
