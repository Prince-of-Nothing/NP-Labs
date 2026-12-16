@echo off
rem Lab 4 runner for Windows: start the broker, a subscriber or a publisher.
rem   run-lab4              choose from the menu (1 broker, 2 subscriber, 3 publisher, h help, q quit)
rem   run-lab4 broker       [-p http|grpc] [-a HOST:PORT] [-d FOLDER]
rem   run-lab4 subscriber   [-b BROKER] [-p http|grpc]
rem   run-lab4 publisher    [-b BROKER] [-p http|grpc]
rem   run-lab4 --help       show this text
rem The work is done by run-lab4.ps1 next to this file.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0run-lab4.ps1" %*
if "%~1"=="" pause
