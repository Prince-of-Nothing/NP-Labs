@echo off
rem connect.cmd: run this on the broker computer (Windows), the PC that runs the Lab 4 broker.
rem It checks that other computers can reach this PC over SSH, and prints the connection line that connect.sh needs
rem on the other computer. The line is also saved to lab4-connect-info.txt in your user folder.
rem Run it as Administrator the first time: it may install the SSH server and open port 22 in the firewall.
rem The work is done by connect-broker.ps1 next to this file.
setlocal

net session >nul 2>&1
if errorlevel 1 (set "ADMIN=") else (set "ADMIN=-Admin")
if "%ADMIN%"=="" echo Not running as Administrator: the setup steps will only report what is missing.
echo.

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0connect-broker.ps1" %ADMIN%
echo.
pause
exit /b 0
