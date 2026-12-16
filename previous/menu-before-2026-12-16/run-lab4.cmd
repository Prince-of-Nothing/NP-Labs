@echo off
rem Lab 4 runner for Windows: three commands, one for each program of the lab.
rem   run-lab4 broker | subscriber | publisher [options]      (run-lab4 --help lists them)
rem The work is done by run-lab4.ps1 next to this file. Double-click it to read the help.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0run-lab4.ps1" %*
if "%~1"=="" pause
