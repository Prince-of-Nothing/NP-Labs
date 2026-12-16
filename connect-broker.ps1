# connect-broker.ps1: runs on the broker computer (Windows), started by connect.cmd. It makes sure that other computers
# can reach this PC over SSH, and prints the one connection line that connect.sh needs on the other computer. The
# line is also saved to lab4-connect-info.txt in your user folder. It does not start or change the broker.
param(
    [switch]$Admin   # connect.cmd sets this when it runs as Administrator. Only the setup steps need it.
)

$sshPort = 22
$infoFile = Join-Path $env:USERPROFILE 'lab4-connect-info.txt'
$script:problems = @()

function Show([string]$text) { Write-Host "   $text" }
function Problem([string]$text) { Show $text; $script:problems += $text }

# 1. SSH server
Write-Host ''
Write-Host '1. SSH server: lets the other computer log in'
$svc = Get-Service -Name sshd -ErrorAction SilentlyContinue
if (-not $svc -and $Admin) {
    Show 'Installing the OpenSSH Server. This can take a minute...'
    try {
        Add-WindowsCapability -Online -Name 'OpenSSH.Server~~~~0.0.1.0' -ErrorAction Stop | Out-Null
    } catch {
        Show "The install failed: $($_.Exception.Message)"
    }
    $svc = Get-Service -Name sshd -ErrorAction SilentlyContinue
}
if (-not $svc) {
    if ($Admin) { Problem 'The OpenSSH Server could not be installed. See the message above.' }
    else { Problem 'The OpenSSH Server is not installed. Right-click connect.cmd and choose Run as administrator.' }
} else {
    if ($Admin -and $svc.StartType -ne 'Automatic') {
        Set-Service -Name sshd -StartupType Automatic
    }
    if ($svc.Status -eq 'Running') {
        Show 'Running.'
    } elseif ($Admin) {
        Start-Service -Name sshd
        Show 'Started. It starts by itself when Windows starts.'
    } else {
        Problem 'The OpenSSH Server is installed but not running. Right-click connect.cmd and choose Run as administrator.'
    }
}

# 2. Firewall
Write-Host ''
Write-Host '2. Firewall: lets SSH connections in on port 22'
$rule = Get-NetFirewallRule -Name 'OpenSSH-Server-In-TCP' -ErrorAction SilentlyContinue
if ($rule -and $rule.Enabled -eq 'True') {
    Show 'Port 22 is open.'
} elseif ($Admin) {
    if ($rule) {
        Enable-NetFirewallRule -Name 'OpenSSH-Server-In-TCP'
    } else {
        New-NetFirewallRule -Name 'OpenSSH-Server-In-TCP' -DisplayName 'OpenSSH Server (sshd)' `
            -Direction Inbound -Protocol TCP -LocalPort $sshPort -Action Allow -Enabled True | Out-Null
    }
    Show 'Port 22 is open now.'
} else {
    Problem 'Port 22 is closed in the firewall. Right-click connect.cmd and choose Run as administrator.'
}

# 3. Address of this PC. The address of the default route is used; the others are listed too.
Write-Host ''
Write-Host '3. Address of this computer on the network'
$ips = @(Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
    Where-Object { $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*' })
$route = Get-NetRoute -DestinationPrefix '0.0.0.0/0' -ErrorAction SilentlyContinue |
    Sort-Object RouteMetric | Select-Object -First 1
$address = $null
if ($route) {
    $address = $ips | Where-Object { $_.InterfaceIndex -eq $route.InterfaceIndex } | Select-Object -First 1
}
if (-not $address) { $address = $ips | Select-Object -First 1 }
if (-not $address) {
    Problem 'No network address was found. Connect this PC to a network, then run connect.cmd again.'
} else {
    foreach ($ip in $ips) {
        $mark = ''
        if ($ip.IPAddress -eq $address.IPAddress) { $mark = '   <- used in the connection line' }
        Show "$($ip.IPAddress)   on $($ip.InterfaceAlias)$mark"
    }
}

# 4. Broker: the other computer reaches it through the SSH connection, so it only has to run here.
Write-Host ''
Write-Host '4. Lab 4 broker on this PC'
$running = 0
if (Get-NetTCPConnection -State Listen -LocalPort 8080 -ErrorAction SilentlyContinue) {
    Show 'HTTP broker: running on port 8080.'
    $running++
}
if (Get-NetTCPConnection -State Listen -LocalPort 5000 -ErrorAction SilentlyContinue) {
    Show 'gRPC broker: running on port 5000.'
    $running++
}
if ($running -eq 0) {
    Show 'No broker is running yet. Start one in its own window and keep it open: run-lab4.cmd broker'
}

# 5. The connection line
Write-Host ''
Write-Host '5. Connection line for the other computer'
if ($address) {
    $line = "$($env:USERNAME)@$($address.IPAddress):$sshPort"
    $lines = @(
        $line,
        '# Copy the first line to the other computer. There, run ./connect.sh and paste the line.',
        '# The password is not in this file. connect.sh asks for it at the SSH prompt.'
    )
    [System.IO.File]::WriteAllLines($infoFile, [string[]]$lines, (New-Object System.Text.UTF8Encoding($false)))
    Write-Host ''
    Write-Host "   $line"
    Write-Host ''
    Show "Also saved to $infoFile"
} else {
    Show 'No line, because no address was found.'
}

# Summary: what to do next
Write-Host ''
if ($script:problems.Count -gt 0) {
    Write-Host 'Not ready yet. Fix this, then run connect.cmd again:'
    foreach ($p in $script:problems) { Write-Host "   - $p" }
    exit 1
}
Write-Host 'Ready. Now, on the other computer:'
Write-Host '   1. In the repository folder, run ./connect.sh (once before: chmod +x connect.sh).'
Write-Host '   2. Paste the line above. Type the Windows password of this account when asked. That is all.'
Write-Host '   3. In another window there, run ./run-lab4.sh subscriber (or publisher).'
if ($running -eq 0) { Write-Host 'Start the broker here (step 4) before you connect.' }
exit 0
