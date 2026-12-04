# Lab 4 - Message Broker manual runner (Windows / PowerShell)
#
# Quick start:
#   .\run-lab4.ps1 demo http
#   .\run-lab4.ps1 demo grpc
#   .\run-lab4.ps1 demo both
#
# Individual roles (open 3 PowerShell windows):
#   .\run-lab4.ps1 broker http
#   .\run-lab4.ps1 subscribe http http://127.0.0.1:8080 grades
#   .\run-lab4.ps1 publish http http://127.0.0.1:8080 grades Phone tok-phone
#
# The Android/phone runner is run-lab4.sh.

param(
    [string]$Command = "menu",
    [string]$P1 = "",
    [string]$P2 = "",
    [string]$P3 = "",
    [string]$P4 = "",
    [string]$P5 = ""
)

$ErrorActionPreference = "Stop"
$Self = [System.Diagnostics.Process]::GetCurrentProcess().MainModule.FileName
$Repo = if ($Self -match '(?i)(powershell|pwsh)\.exe$') { $PSScriptRoot } else { Split-Path -Parent $Self }
$Bin = if ($env:LAB4_BIN) { $env:LAB4_BIN } else { Join-Path $Repo "dist\win-test" }
$Work = if ($env:LAB4_WORK) { $env:LAB4_WORK } else { Join-Path $HOME "lab4-manual" }
$HttpPort = if ($env:LAB4_HTTP_PORT) { [int]$env:LAB4_HTTP_PORT } else { 8080 }
$GrpcPort = if ($env:LAB4_GRPC_PORT) { [int]$env:LAB4_GRPC_PORT } else { 5000 }
$DemoHttpPort = if ($env:LAB4_DEMO_HTTP_PORT) { [int]$env:LAB4_DEMO_HTTP_PORT } else { 18080 }
$DemoGrpcPort = if ($env:LAB4_DEMO_GRPC_PORT) { [int]$env:LAB4_DEMO_GRPC_PORT } else { 15000 }
$script:Fails = 0

function Info($m) { Write-Host $m -ForegroundColor Cyan }
function Ok($m) { Write-Host "PASS $m" -ForegroundColor Green }
function Bad($m) { Write-Host "FAIL $m" -ForegroundColor Red; $script:Fails++ }
function Die($m) { Write-Host "ERROR $m" -ForegroundColor Red; exit 1 }

function Ensure-Bins {
    $names = "http-broker","http-publisher","http-subscriber","grpc-broker","grpc-publisher","grpc-subscriber"
    $missing = @()
    foreach ($n in $names) {
        if (-not (Test-Path (Join-Path $Bin "lab4-$n.exe"))) { $missing += $n }
    }
    if ($missing.Count -eq 0) { return }
    if (-not (Get-Command go -ErrorAction SilentlyContinue)) {
        Die "Lab 4 binaries are missing in $Bin and Go is not installed."
    }
    Info "Building Lab 4 binaries in $Bin ..."
    New-Item -ItemType Directory -Force $Bin | Out-Null
    $env:CGO_ENABLED = "0"
    Push-Location (Join-Path $Repo "Lab4\part1-http\go")
    try {
        go build -o (Join-Path $Bin "lab4-http-broker.exe") .\broker
        go build -o (Join-Path $Bin "lab4-http-publisher.exe") .\publisher
        go build -o (Join-Path $Bin "lab4-http-subscriber.exe") .\subscriber
    } finally { Pop-Location }
    Push-Location (Join-Path $Repo "Lab4\part2-grpc\go")
    try {
        go build -o (Join-Path $Bin "lab4-grpc-broker.exe") .\broker
        go build -o (Join-Path $Bin "lab4-grpc-publisher.exe") .\publisher
        go build -o (Join-Path $Bin "lab4-grpc-subscriber.exe") .\subscriber
    } finally { Pop-Location }
}

function Write-Tokens($dir) {
    New-Item -ItemType Directory -Force $dir | Out-Null
    @(
        "tok-teacher teacher grades,news",
        "tok-phone phone grades",
        "tok-cs cs csharpcheck"
    ) | Set-Content -Path (Join-Path $dir "tokens.txt") -Encoding ascii
}

function Assert-Equal($got, $want, $label) {
    if ("$got" -eq "$want") { Ok "$label ($got)" } else { Bad "$label (got '$got', want '$want')" }
}
function Assert-Contains($text, $needle, $label) {
    if ("$text" -match [regex]::Escape($needle)) { Ok $label } else { Bad "$label (missing: $needle)" }
}

function Wait-Http($port) {
    for ($i = 0; $i -lt 60; $i++) {
        try {
            Invoke-WebRequest -Uri "http://127.0.0.1:$port/topics" -UseBasicParsing -TimeoutSec 1 | Out-Null
            return
        } catch { Start-Sleep -Milliseconds 100 }
    }
    Die "HTTP broker did not start on port $port"
}

function Http-Post($port, $topic, $token, $body) {
    $headers = @{}
    if ($token) { $headers["Authorization"] = "Bearer $token" }
    try {
        $r = Invoke-WebRequest -Uri "http://127.0.0.1:$port/topics/$topic/messages" `
            -Method Post -Body $body -ContentType "application/json" -Headers $headers -UseBasicParsing
        return [int]$r.StatusCode
    } catch {
        if ($_.Exception.Response) { return [int]$_.Exception.Response.StatusCode.value__ }
        return 0
    }
}

function Json-Count($path) {
    if (-not (Test-Path $path)) { return 0 }
    try { $d = Get-Content $path -Raw | ConvertFrom-Json; return @($d).Count } catch { return 0 }
}
function Json-LastId($path) {
    if (-not (Test-Path $path)) { return 0 }
    try {
        $d = Get-Content $path -Raw | ConvertFrom-Json
        if (-not $d) { return 0 }
        return ($d | Select-Object -Last 1).id
    } catch { return 0 }
}

function Stop-Proc($p) {
    if ($p) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
}

function Start-Logged($exe, $argList, $outLog, $errLog) {
    Start-Process -FilePath $exe -ArgumentList $argList `
        -RedirectStandardOutput $outLog -RedirectStandardError $errLog `
        -PassThru -WindowStyle Hidden
}

function Run-Logged($exe, [string[]]$argList, $inFile, $outLog, $errLog) {
    $p = Start-Process -FilePath $exe -ArgumentList $argList `
        -RedirectStandardInput $inFile -RedirectStandardOutput $outLog -RedirectStandardError $errLog `
        -PassThru -WindowStyle Hidden
    $p.WaitForExit(30000) | Out-Null
}

function Demo-Http {
    $dir = Join-Path $Work ("http-demo-" + (Get-Date -Format "HHmmss"))
    New-Item -ItemType Directory -Force $dir | Out-Null
    Write-Tokens $dir
    Info "=== HTTP demo on port $DemoHttpPort ==="
    Info "work dir: $dir"
    $binPath = Join-Path $Bin "lab4-http-broker.exe"
    $pubPath = Join-Path $Bin "lab4-http-publisher.exe"
    $subPath = Join-Path $Bin "lab4-http-subscriber.exe"

    $broker = Start-Logged $binPath @("-addr", "127.0.0.1:$DemoHttpPort", "-data", (Join-Path $dir "data"), "-tokens", (Join-Path $dir "tokens.txt")) (Join-Path $dir "broker.out.log") (Join-Path $dir "broker.err.log")
    Wait-Http $DemoHttpPort
    $sub = Start-Logged $subPath @("http://127.0.0.1:$DemoHttpPort", "grades") (Join-Path $dir "sub1.out.log") (Join-Path $dir "sub1.err.log")
    Start-Sleep -Seconds 1

    @("hello from the HTTP publisher 1", "hello from the HTTP publisher 2", "hello from the HTTP publisher 3") |
        Set-Content -Path (Join-Path $dir "pub1.in.txt") -Encoding ascii
    Run-Logged -exe $pubPath -argList @("http://127.0.0.1:$DemoHttpPort", "grades", "Phone", "tok-phone") -inFile (Join-Path $dir "pub1.in.txt") -outLog (Join-Path $dir "pub1.out.log") -errLog (Join-Path $dir "pub1.err.log")
    Start-Sleep -Seconds 1

    $subLines = @(Get-Content (Join-Path $dir "sub1.out.log") | Where-Object { $_ -match "^\[" }).Count
    Assert-Equal $subLines 3 "HTTP Task 1: subscriber received 3 messages"

    $no = Http-Post $DemoHttpPort "grades" "" '{"sender":"x","body":"no token"}'
    $bad = Http-Post $DemoHttpPort "grades" "tok-bogus" '{"sender":"x","body":"bad token"}'
    $wrong = Http-Post $DemoHttpPort "news" "tok-phone" '{"sender":"x","body":"wrong topic"}'
    $valid = Http-Post $DemoHttpPort "grades" "tok-phone" '{"sender":"x","body":"valid"}'
    Assert-Equal $no 401 "HTTP Task 3: no token"
    Assert-Equal $bad 401 "HTTP Task 3: unknown token"
    Assert-Equal $wrong 403 "HTTP Task 3: wrong topic"
    Assert-Equal $valid 202 "HTTP Task 3: allowed token"

    Stop-Proc $sub
    $data = Join-Path $dir "data\grades\messages.json"
    $before = Json-Count $data
    Assert-Equal $before 4 "HTTP Task 2: 4 messages persisted before restart"

    Stop-Proc $broker
    $broker = Start-Logged $binPath @("-addr", "127.0.0.1:$DemoHttpPort", "-data", (Join-Path $dir "data"), "-tokens", (Join-Path $dir "tokens.txt")) (Join-Path $dir "broker-restart.out.log") (Join-Path $dir "broker-restart.err.log")
    Wait-Http $DemoHttpPort
    $sub2 = Start-Logged $subPath @("http://127.0.0.1:$DemoHttpPort", "grades") (Join-Path $dir "sub2.out.log") (Join-Path $dir "sub2.err.log")
    Start-Sleep -Seconds 1
    "after restart" | Set-Content -Path (Join-Path $dir "pub2.in.txt") -Encoding ascii
    Run-Logged -exe $pubPath -argList @("http://127.0.0.1:$DemoHttpPort", "grades", "Phone", "tok-phone") -inFile (Join-Path $dir "pub2.in.txt") -outLog (Join-Path $dir "pub2.out.log") -errLog (Join-Path $dir "pub2.err.log")
    Start-Sleep -Seconds 1
    $after = Json-Count $data
    $last = Json-LastId $data
    Assert-Equal $after 5 "HTTP Task 2: 5 messages persisted after restart"
    Assert-Equal $last 5 "HTTP Task 2: next id is 5"

    Info "--- subscriber (before restart) ---"; Get-Content (Join-Path $dir "sub1.out.log")
    Info "--- publisher ---"; Get-Content (Join-Path $dir "pub1.out.log")
    Info "--- subscriber (after restart) ---"; Get-Content (Join-Path $dir "sub2.out.log")
    Info "--- auth ---"; "no-token=$no bad-token=$bad wrong-topic=$wrong allowed=$valid"
    Info "logs: $dir"
    Stop-Proc $sub2
    Stop-Proc $broker
    if ($script:Fails -eq 0) { Info "HTTP demo finished: all checks passed." } else { Info "HTTP demo finished with failures." }
}

function Grpc-Publish($port, $topic, $sender, $token, $line, $dir, $name) {
    $inFile = Join-Path $dir "$name.in.txt"
    $outLog = Join-Path $dir "$name.out.log"
    $errLog = Join-Path $dir "$name.err.log"
    Set-Content -Path $inFile -Value $line -Encoding ascii
    $pubArgs = @("127.0.0.1:$port", $topic, $sender)
    if ($token) { $pubArgs += $token }
    Run-Logged -exe (Join-Path $Bin "lab4-grpc-publisher.exe") -argList $pubArgs -inFile $inFile -outLog $outLog -errLog $errLog
    return ((Get-Content $outLog -ErrorAction SilentlyContinue) + (Get-Content $errLog -ErrorAction SilentlyContinue) | Out-String)
}

function Demo-Grpc {
    $dir = Join-Path $Work ("grpc-demo-" + (Get-Date -Format "HHmmss"))
    New-Item -ItemType Directory -Force $dir | Out-Null
    Write-Tokens $dir
    Info "=== gRPC demo on port $DemoGrpcPort ==="
    Info "work dir: $dir"
    $binPath = Join-Path $Bin "lab4-grpc-broker.exe"
    $subPath = Join-Path $Bin "lab4-grpc-subscriber.exe"

    $broker = Start-Logged $binPath @("-addr", "127.0.0.1:$DemoGrpcPort", "-data", (Join-Path $dir "data"), "-tokens", (Join-Path $dir "tokens.txt")) (Join-Path $dir "broker.out.log") (Join-Path $dir "broker.err.log")
    Start-Sleep -Seconds 1
    $sub = Start-Logged $subPath @("127.0.0.1:$DemoGrpcPort", "grades") (Join-Path $dir "sub1.out.log") (Join-Path $dir "sub1.err.log")
    Start-Sleep -Seconds 1

    $in1 = Join-Path $dir "pub1.in.txt"
    @("hello from the gRPC publisher 1", "hello from the gRPC publisher 2", "hello from the gRPC publisher 3") |
        Set-Content -Path $in1 -Encoding ascii
    Run-Logged -exe (Join-Path $Bin "lab4-grpc-publisher.exe") -argList @("127.0.0.1:$DemoGrpcPort", "grades", "Phone", "tok-phone") -inFile $in1 -outLog (Join-Path $dir "pub1.out.log") -errLog (Join-Path $dir "pub1.err.log")
    Start-Sleep -Seconds 1

    $subLines = @(Get-Content (Join-Path $dir "sub1.out.log") | Where-Object { $_ -match "^\[" }).Count
    Assert-Equal $subLines 3 "gRPC Task 1: subscriber received 3 messages"

    $no = Grpc-Publish $DemoGrpcPort "grades" "Phone" "" "x" $dir "auth-no"
    $bad = Grpc-Publish $DemoGrpcPort "grades" "Phone" "tok-bogus" "x" $dir "auth-bad"
    $wrong = Grpc-Publish $DemoGrpcPort "news" "Phone" "tok-phone" "x" $dir "auth-wrong"
    $valid = Grpc-Publish $DemoGrpcPort "grades" "Phone" "tok-phone" "valid" $dir "auth-valid"
    Assert-Contains $no "Unauthenticated" "gRPC Task 3: no token"
    Assert-Contains $bad "Unauthenticated" "gRPC Task 3: unknown token"
    Assert-Contains $wrong "PermissionDenied" "gRPC Task 3: wrong topic"
    Assert-Contains $valid "Published id=4" "gRPC Task 3: allowed token"

    Stop-Proc $sub
    $data = Join-Path $dir "data\grades\messages.json"
    $before = Json-Count $data
    Assert-Equal $before 4 "gRPC Task 2: 4 messages persisted before restart"

    Stop-Proc $broker
    $broker = Start-Logged $binPath @("-addr", "127.0.0.1:$DemoGrpcPort", "-data", (Join-Path $dir "data"), "-tokens", (Join-Path $dir "tokens.txt")) (Join-Path $dir "broker-restart.out.log") (Join-Path $dir "broker-restart.err.log")
    Start-Sleep -Seconds 1
    $sub2 = Start-Logged $subPath @("127.0.0.1:$DemoGrpcPort", "grades") (Join-Path $dir "sub2.out.log") (Join-Path $dir "sub2.err.log")
    Start-Sleep -Seconds 1
    $in2 = Join-Path $dir "pub2.in.txt"
    Set-Content -Path $in2 -Value "after restart" -Encoding ascii
    Run-Logged -exe (Join-Path $Bin "lab4-grpc-publisher.exe") -argList @("127.0.0.1:$DemoGrpcPort", "grades", "Phone", "tok-phone") -inFile $in2 -outLog (Join-Path $dir "pub2.out.log") -errLog (Join-Path $dir "pub2.err.log")
    Start-Sleep -Seconds 1
    $after = Json-Count $data
    $last = Json-LastId $data
    Assert-Equal $after 5 "gRPC Task 2: 5 messages persisted after restart"
    Assert-Equal $last 5 "gRPC Task 2: next id is 5"

    Info "--- subscriber (before restart) ---"; Get-Content (Join-Path $dir "sub1.out.log")
    Info "--- publisher ---"; Get-Content (Join-Path $dir "pub1.out.log")
    Info "--- subscriber (after restart) ---"; Get-Content (Join-Path $dir "sub2.out.log")
    Info "--- auth ---"; $no.Trim(); $bad.Trim(); $wrong.Trim(); $valid.Trim()
    Info "logs: $dir"
    Stop-Proc $sub2
    Stop-Proc $broker
    if ($script:Fails -eq 0) { Info "gRPC demo finished: all checks passed." } else { Info "gRPC demo finished with failures." }
}

function Command-Check {
    Write-Host "repo:       $Repo"
    Write-Host "binaries:   $Bin"
    Write-Host "work dir:   $Work"
    Write-Host "HTTP port:  $HttpPort (demo: $DemoHttpPort)"
    Write-Host "gRPC port:  $GrpcPort (demo: $DemoGrpcPort)"
    Write-Host "go:         $(go version 2>$null)"
    Write-Host "dotnet:     $(dotnet --version 2>$null)"
    Write-Host "curl:       $(curl.exe --version 2>$null | Select-Object -First 1)"
    $missing = 0
    foreach ($n in "http-broker","http-publisher","http-subscriber","grpc-broker","grpc-publisher","grpc-subscriber") {
        $p = Join-Path $Bin "lab4-$n.exe"
        if (Test-Path $p) { Write-Host "  ok  $p" } else { Write-Host "  MISSING  $p" -ForegroundColor Red; $missing++ }
    }
    if ($missing -eq 0) { Ok "All six Lab 4 binaries are present." } else { Bad "Some binaries are missing; run: .\run-lab4.ps1 build" }
}

function Command-Build {
    Ensure-Bins
    Ok "Lab 4 binaries built in $Bin"
}

function Command-Broker {
    $proto = if ($P1 -eq "grpc") { "grpc" } else { "http" }
    $port = if ($proto -eq "grpc") { $GrpcPort } else { $HttpPort }
    $addr = if ($P2) { $P2 } else { "0.0.0.0:$port" }
    $dir = Join-Path $Work "$proto-broker"
    $data = Join-Path $dir "data"
    $tokens = Join-Path $dir "tokens.txt"
    Ensure-Bins; Write-Tokens $dir
    Info "Broker: $proto on $addr"
    Info "Data:   $data"
    Info "Tokens: $tokens"
    # A console child keeps the broker's stderr out of PowerShell's error stream under ps2exe.
    Start-Process -FilePath (Join-Path $Bin "lab4-$proto-broker.exe") -NoNewWindow -Wait -ArgumentList @(
        "-addr", "`"$addr`"", "-data", "`"$data`"", "-tokens", "`"$tokens`""
    )
}

function Command-Subscribe {
    $proto = if ($P1) { $P1 } else { "http" }
    if (-not $P2) { Die "usage: .\run-lab4.ps1 subscribe <http|grpc> <broker-url> [topic]" }
    $url = $P2
    $topic = if ($P3) { $P3 } else { "grades" }
    Ensure-Bins
    if ($proto -eq "grpc") {
        $url = $url -replace '^https?://',''
        & (Join-Path $Bin "lab4-grpc-subscriber.exe") $url $topic
    } else {
        if ($url -notmatch '^https?://') { $url = "http://$url" }
        & (Join-Path $Bin "lab4-http-subscriber.exe") $url $topic
    }
}

function Command-Publish {
    $proto = if ($P1) { $P1 } else { "http" }
    if (-not $P2) { Die "usage: .\run-lab4.ps1 publish <http|grpc> <broker-url> [topic] [sender] [token]" }
    $url = $P2
    $topic = if ($P3) { $P3 } else { "grades" }
    $sender = if ($P4) { $P4 } else { "Phone" }
    $token = if ($P5) { $P5 } else { "tok-phone" }
    Ensure-Bins
    if ($proto -eq "grpc") {
        $url = $url -replace '^https?://',''
        & (Join-Path $Bin "lab4-grpc-publisher.exe") $url $topic $sender $token
    } else {
        if ($url -notmatch '^https?://') { $url = "http://$url" }
        & (Join-Path $Bin "lab4-http-publisher.exe") $url $topic $sender $token
    }
}

function Command-Stop {
    $procs = Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -and $_.CommandLine -like "*$Bin\lab4-*" }
    if ($procs) {
        foreach ($p in $procs) { Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue }
        Write-Host "Stopped $($procs.Count) Lab 4 process(es)."
    } else {
        Write-Host "No Lab 4 processes are running."
    }
}

function Command-Status {
    Write-Host "Lab 4 processes:"
    Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -and $_.CommandLine -like "*$Bin\lab4-*" } |
        Select-Object ProcessId, CommandLine | Format-Table -AutoSize
    Write-Host "Listeners on $HttpPort / ${GrpcPort}:"
    Get-NetTCPConnection -State Listen -ErrorAction SilentlyContinue |
        Where-Object { $_.LocalPort -in @($HttpPort, $GrpcPort) } |
        Select-Object LocalAddress, LocalPort, OwningProcess | Format-Table -AutoSize
}

function Menu {
    while ($true) {
        Write-Host ""
        Info "Lab 4 - Message Broker manual runner"
        Write-Host "  1) Guided HTTP demo (all three tasks)"
        Write-Host "  2) Guided gRPC demo (all three tasks)"
        Write-Host "  3) Guided both demos"
        Write-Host "  4) Start HTTP broker (foreground)"
        Write-Host "  5) Start gRPC broker (foreground)"
        Write-Host "  6) Start a subscriber"
        Write-Host "  7) Start a publisher"
        Write-Host "  8) Check setup"
        Write-Host "  9) Stop Lab 4 processes"
        Write-Host " 10) Show status"
        Write-Host "  0) Exit"
        $choice = Read-Host "Choose"
        switch ($choice) {
            "1" { Demo-Http }
            "2" { Demo-Grpc }
            "3" { Demo-Http; Demo-Grpc }
            "4" { Command-Broker }
            "5" { $P1 = "grpc"; Command-Broker }
            "6" {
                $P1 = Read-Host "Protocol [http/grpc] (http)"; if (-not $P1) { $P1 = "http" }
                $default = if ($P1 -eq "grpc") { "127.0.0.1:$GrpcPort" } else { "http://127.0.0.1:$HttpPort" }
                $P2 = Read-Host "Broker URL ($default)"; if (-not $P2) { $P2 = $default }
                $P3 = Read-Host "Topic (grades)"; if (-not $P3) { $P3 = "grades" }
                Command-Subscribe
            }
            "7" {
                $P1 = Read-Host "Protocol [http/grpc] (http)"; if (-not $P1) { $P1 = "http" }
                $default = if ($P1 -eq "grpc") { "127.0.0.1:$GrpcPort" } else { "http://127.0.0.1:$HttpPort" }
                $P2 = Read-Host "Broker URL ($default)"; if (-not $P2) { $P2 = $default }
                $P3 = Read-Host "Topic (grades)"; if (-not $P3) { $P3 = "grades" }
                $P4 = Read-Host "Sender (Phone)"; if (-not $P4) { $P4 = "Phone" }
                $P5 = Read-Host "Token (tok-phone)"; if (-not $P5) { $P5 = "tok-phone" }
                Command-Publish
            }
            "8" { Command-Check }
            "9" { Command-Stop }
            "10" { Command-Status }
            "0" { return }
            default { Write-Host "Unknown choice." }
        }
    }
}

switch ($Command.ToLower()) {
    "demo" {
        Ensure-Bins
        $proto = if ($P1) { $P1.ToLower() } else { "both" }
        switch ($proto) {
            "http" { Demo-Http }
            "grpc" { Demo-Grpc }
            "both" { Demo-Http; Demo-Grpc }
            default { Die "usage: .\run-lab4.ps1 demo [http|grpc|both]" }
        }
        if ($script:Fails -ne 0) { exit 1 }
    }
    "broker" { Command-Broker }
    "subscribe" { Command-Subscribe }
    "subscriber" { Command-Subscribe }
    "sub" { Command-Subscribe }
    "publish" { Command-Publish }
    "pub" { Command-Publish }
    "check" { Command-Check }
    "build" { Command-Build }
    "stop" { Command-Stop }
    "status" { Command-Status }
    "menu" { Menu }
    "help" {
        if ($Self -match '(?i)(powershell|pwsh)\.exe$') { Get-Content $MyInvocation.MyCommand.Path | Select-Object -First 35 }
        else { Info "usage: .\run-lab4.exe [demo http|grpc|both | broker|subscribe|publish|check|build|stop|status]" }
    }
    default { Die "unknown command: $Command (try: .\run-lab4.ps1 help)" }
}
