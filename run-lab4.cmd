@echo off
rem Lab 4 runner for Windows. Double-click it for the menu, or run it from a terminal:
rem   run-lab4.cmd            the menu
rem   run-lab4.cmd demo       the guided demo (both protocols)
rem   run-lab4.cmd demo http  one protocol; other commands: see RUN-LAB4.md
rem The script is run with -ExecutionPolicy Bypass for this one run only; nothing is changed on the computer.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0run-lab4.ps1" %*
set RC=%ERRORLEVEL%
if "%~1"=="" pause
exit /b %RC%
