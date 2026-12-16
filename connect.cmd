@echo off
rem Connects this PC to a Lab 4 broker that runs on another computer, over SSH.
rem   connect.cmd
rem It asks for the broker computer's address, your SSH user name there, the SSH port and the broker to reach, then
rem opens an SSH session that forwards the broker's port to this PC. While the session is open, run-lab4 subscriber
rem and publisher find the broker at localhost. The broker computer needs an SSH server running (see RUN-LAB4.md).
setlocal

where ssh >nul 2>&1
if errorlevel 1 goto :no_ssh

echo Broker computer: its host name or IP address, for example 192.168.1.20
set "HOST="
set /p "HOST=Address: "
if not defined HOST (echo ERROR type the host name or IP address of the broker computer & goto :fail)
if "%HOST:~0,1%"=="-" (echo ERROR the address must not start with a dash & goto :fail)

set "SSHUSER="
set /p "SSHUSER=SSH user name on the broker computer (Enter for the name used on this PC): "
set "TARGET=%HOST%"
if defined SSHUSER set "TARGET=%SSHUSER%@%HOST%"

set "SSHPORT="
set /p "SSHPORT=SSH port on the broker computer [22]: "
if not defined SSHPORT set "SSHPORT=22"
for /f "delims=0123456789" %%X in ("%SSHPORT%") do (echo ERROR the SSH port must be a number & goto :fail)

set "CHOICE="
set /p "CHOICE=Broker to reach: 1 http (port 8080), 2 grpc (port 5000), 3 both [3]: "
if not defined CHOICE set "CHOICE=3"
if /i "%CHOICE%"=="http" set "CHOICE=1"
if /i "%CHOICE%"=="grpc" set "CHOICE=2"
if /i "%CHOICE%"=="both" set "CHOICE=3"
set "PORTS="
set "FWD="
if "%CHOICE%"=="1" (
  set "PORTS=8080"
  set "FWD=-L 8080:localhost:8080"
)
if "%CHOICE%"=="2" (
  set "PORTS=5000"
  set "FWD=-L 5000:localhost:5000"
)
if "%CHOICE%"=="3" (
  set "PORTS=8080 5000"
  set "FWD=-L 8080:localhost:8080 -L 5000:localhost:5000"
)
if not defined PORTS (echo ERROR answer 1, 2 or 3 & goto :fail)

rem A port that this PC already uses (for example a broker started here) would stop the forwarding.
set "BUSY="
for %%P in (%PORTS%) do call :check_port %%P
if defined BUSY (
  echo WARNING something on this PC already uses port%BUSY%, for example a broker started here.
  echo The connection needs the port free. Stop that program, or choose the other broker, then run this again.
  goto :fail
)

echo.
echo Connecting to %TARGET% (SSH port %SSHPORT%). This PC's localhost forwards to the broker computer:
for %%P in (%PORTS%) do echo   localhost:%%P is port %%P on the broker computer
echo.
echo Leave this window open. The first time, SSH asks you to confirm the broker computer's key: type yes.
echo Then, in other windows on this PC:
echo   1. On the broker computer, start the broker: run-lab4.cmd broker (or ./run-lab4.sh broker).
echo   2. Here: run-lab4.cmd subscriber (or publisher). If it says no broker answers, type /port 8080
echo      (or /port 5000 for grpc) at its prompt.
echo   3. Type exit in this window to close the connection.
echo.
ssh -o ServerAliveInterval=30 -o ServerAliveCountMax=3 -o ExitOnForwardFailure=yes -p %SSHPORT% %FWD% "%TARGET%"
if errorlevel 1 echo The SSH connection ended with an error. See the messages above.
echo.
pause
exit /b 0

:no_ssh
echo The ssh client is not installed on this PC. Install the OpenSSH Client:
echo   Settings ^> Apps ^> Optional features ^> Add a feature ^> OpenSSH Client
echo or, as Administrator in PowerShell:
echo   Add-WindowsCapability -Online -Name OpenSSH.Client~~~~0.0.1.0
echo Then run this again. Git Bash has its own ssh: run ./connect.sh there.
goto :fail

:check_port
powershell -NoProfile -Command "if (Get-NetTCPConnection -State Listen -LocalPort %~1 -ErrorAction SilentlyContinue) { exit 1 } else { exit 0 }"
if errorlevel 1 set "BUSY=%BUSY% %~1"
exit /b 0

:fail
echo.
pause
exit /b 1
