# Lab 4 - Message Broker manual runner (Windows / PowerShell)
#
# Quick start, on Windows (Go 1.26 or later is needed once, to build the programs):
#   .\run-lab4.cmd            the menu: demos, brokers, subscribers, publishers, admin
#   .\run-lab4.cmd demo       a complete local demo (both protocols) with PASS/FAIL lines
#   .\run-lab4.cmd demo http  or only one protocol: http, grpc
# run-lab4.cmd runs this script with the execution policy that lets it start, so nothing has to be
# changed on the computer. The same commands work as .\run-lab4.ps1 in a PowerShell window once
# the policy allows it. Linux and macOS: ./run-lab4.sh (the same commands).
#
# The binaries are built for this computer into dist\windows-amd64 (or windows-arm64) and rebuilt
# when the Go sources change. The first broker or demo copies the sample tokens and accounts
# (Lab4\*.example.txt) into the work folder.
#
# Individual roles (open 3 PowerShell windows):
#   .\run-lab4.ps1 broker http
#   .\run-lab4.ps1 subscribe http http://127.0.0.1:8080 grades
#   .\run-lab4.ps1 publish http http://127.0.0.1:8080 grades Phone tok-phone
#
# A subscriber can follow several topics, and a named subscriber also receives the
# messages it missed while it was away:
#   .\run-lab4.ps1 subscribe http http://127.0.0.1:8080 grades,news
#   .\run-lab4.ps1 subscribe http http://127.0.0.1:8080 grades,news phone
#
# Extension beyond the assignment: subscriber accounts and the admin commands.
#   .\run-lab4.ps1 admin http publishers list
#   .\run-lab4.ps1 admin http publishers add alice grades,news
#   .\run-lab4.ps1 admin http subscribers add bob grades,news       (prints the account token)
#   .\run-lab4.ps1 subscribe http http://127.0.0.1:8080 grades,news bob <account-token>
# The admin commands edit tokens.txt and subscribers.txt of the broker folder (no network
# interface), the running broker reads both files again at every use.
#
# Other commands: check, build (always rebuilds), stop, status.
# run-lab4.exe is a small launcher that starts this script, so the exe and the
# script can never differ. The Linux, macOS and phone runner is run-lab4.sh.

param(
    [string]$Command = "menu",
    [string]$P1 = "",
    [string]$P2 = "",
    [string]$P3 = "",
    [string]$P4 = "",
    [string]$P5 = ""
)
# Whatever does not fit P1..P5 (the arguments of the admin command)
$ScriptArgs = $args

$ErrorActionPreference = "Stop"
$Self = [System.Diagnostics.Process]::GetCurrentProcess().MainModule.FileName
$Repo = if ($Self -match '(?i)(powershell|pwsh)(\.exe)?$') { $PSScriptRoot } else { Split-Path -Parent $Self }
# dist\windows-amd64 or dist\windows-arm64, depending on the processor of this computer
$Arch = if ($env:PROCESSOR_ARCHITECTURE -eq "ARM64") { "arm64" } else { "amd64" }
$Bin = if ($env:LAB4_BIN) { $env:LAB4_BIN } else { Join-Path $Repo "dist\windows-$Arch" }
$Work = if ($env:LAB4_WORK) { $env:LAB4_WORK } else { Join-Path $HOME "lab4-manual" }
$HttpPort = if ($env:LAB4_HTTP_PORT) { [int]$env:LAB4_HTTP_PORT } else { 8080 }
$GrpcPort = if ($env:LAB4_GRPC_PORT) { [int]$env:LAB4_GRPC_PORT } else { 5000 }
$DemoHttpPort = if ($env:LAB4_DEMO_HTTP_PORT) { [int]$env:LAB4_DEMO_HTTP_PORT } else { 18080 }
$DemoGrpcPort = if ($env:LAB4_DEMO_GRPC_PORT) { [int]$env:LAB4_DEMO_GRPC_PORT } else { 15000 }
# The tokens file of the "broker" command. Default: <work dir>\<proto>-broker\tokens.txt.
# The runner creates it only when it is missing and never overwrites it.
$TokensOverride = $env:LAB4_TOKENS
$BinNames = "http-broker","http-publisher","http-subscriber","grpc-broker","grpc-publisher","grpc-subscriber"
$script:Fails = 0
$script:PubSeq = 0

function Info($m) { Write-Host $m -ForegroundColor Cyan }
function Ok($m) { Write-Host "PASS $m" -ForegroundColor Green }
function Bad($m) { Write-Host "FAIL $m" -ForegroundColor Red; $script:Fails++ }
function Die($m) { Write-Host "ERROR $m" -ForegroundColor Red; exit 1 }

# ---------------------------------------------------------------- binaries

function Bins-Missing {
    foreach ($n in $BinNames) {
        if (-not (Test-Path (Join-Path $Bin "lab4-$n.exe"))) { return $true }
    }
    return $false
}

# True when a Go source file is newer than one of the binaries, so the binaries no
# longer match the code. Only checked when Go is installed.
function Bins-Stale {
    if (-not (Get-Command go -ErrorAction SilentlyContinue)) { return $false }
    $newest = $null
    foreach ($part in "Lab4\part1-http\go", "Lab4\part2-grpc\go") {
        $d = Join-Path $Repo $part
        if (-not (Test-Path $d)) { return $false }
        $f = Get-ChildItem -Path $d -Recurse -Filter "*.go" -File -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTimeUtc -Descending | Select-Object -First 1
        if ($f -and (($null -eq $newest) -or ($f.LastWriteTimeUtc -gt $newest))) { $newest = $f.LastWriteTimeUtc }
    }
    if ($null -eq $newest) { return $false }
    foreach ($n in $BinNames) {
        $p = Join-Path $Bin "lab4-$n.exe"
        if ((Test-Path $p) -and ((Get-Item $p).LastWriteTimeUtc -lt $newest)) { return $true }
    }
    return $false
}

function Go-Build($out, $pkg) {
    go build -o $out $pkg
    if ($LASTEXITCODE -ne 0) {
        Die "Go build failed for $pkg. If a Lab 4 program is still running, close it first (.\run-lab4.ps1 stop): Windows cannot replace a running .exe."
    }
}

# Builds the binaries when they are missing or older than the Go sources.
# Ensure-Bins -Force always rebuilds (the build command).
function Ensure-Bins([switch]$Force) {
    if ((-not $Force) -and (-not (Bins-Missing)) -and (-not (Bins-Stale))) { return }
    if ($Force) { Info "Building the Lab 4 binaries with Go ..." }
    elseif (Bins-Missing) { Info "Lab 4 binaries not found in $Bin; building them with Go ..." }
    else { Info "The Go sources are newer than the binaries in $Bin; rebuilding ..." }
    if (-not (Get-Command go -ErrorAction SilentlyContinue)) {
        Die "Go is not installed, so the Lab 4 binaries in $Bin cannot be built."
    }
    New-Item -ItemType Directory -Force $Bin | Out-Null
    $env:CGO_ENABLED = "0"
    Push-Location (Join-Path $Repo "Lab4\part1-http\go")
    try {
        Go-Build (Join-Path $Bin "lab4-http-broker.exe") ".\broker"
        Go-Build (Join-Path $Bin "lab4-http-publisher.exe") ".\publisher"
        Go-Build (Join-Path $Bin "lab4-http-subscriber.exe") ".\subscriber"
    } finally { Pop-Location }
    Push-Location (Join-Path $Repo "Lab4\part2-grpc\go")
    try {
        Go-Build (Join-Path $Bin "lab4-grpc-broker.exe") ".\broker"
        Go-Build (Join-Path $Bin "lab4-grpc-publisher.exe") ".\publisher"
        Go-Build (Join-Path $Bin "lab4-grpc-subscriber.exe") ".\subscriber"
    } finally { Pop-Location }
}

# ---------------------------------------------------------------- tokens

# On the first run a broker folder gets the sample tokens and accounts of the lab (Lab4\*.example.txt).
# An existing file is never touched, so what you edit stays. The brokers read the files again at every use.
function Ensure-Config($tokens, $subs) {
    New-Item -ItemType Directory -Force (Split-Path -Parent $tokens) | Out-Null
    if (-not (Test-Path $tokens)) {
        $example = Join-Path $Repo "Lab4\tokens.example.txt"
        if (Test-Path $example) { Copy-Item $example $tokens } else { Write-Tokens $tokens }
    }
    $subsExample = Join-Path $Repo "Lab4\subscribers.example.txt"
    if ($subs -and (-not (Test-Path $subs)) -and (Test-Path $subsExample)) { Copy-Item $subsExample $subs }
}

# Creates the tokens file only when it is missing. An existing file is never touched,
# so what you edit stays. The brokers read it again on every publish.
function Write-Tokens($file) {
    if (Test-Path $file) { return }
    New-Item -ItemType Directory -Force (Split-Path -Parent $file) | Out-Null
    @(
        "tok-teacher teacher grades,news,sports,alerts",
        "tok-phone phone grades",
        "tok-cs cs csharpcheck"
    ) | Set-Content -Path $file -Encoding ascii
    # the tokens are stored as hashes, the same as "broker admin publishers hash" does
    & (Join-Path $Bin "lab4-http-broker.exe") admin -tokens $file publishers hash | Out-Null
}

# ---------------------------------------------------------------- helpers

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

# Wait until a log file contains the text (up to $seconds). Returns $true or $false.
function Wait-Log($file, $text, $seconds = 5) {
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        if (Test-Path $file) {
            $c = Get-Content $file -Raw -ErrorAction SilentlyContinue
            if ($c -and $c.Contains($text)) { return $true }
        }
        Start-Sleep -Milliseconds 100
    }
    return $false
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

# The messages saved on disk for one topic. The broker keeps the newest messages in
# messages.journal (one JSON line per message, flushed at every publish) and folds
# them into messages.json every 100 messages, so both files are read. A last line
# cut short by a crash is ignored. Returns an object with Count and Last (newest id).
function Topic-Stat($dir, $topic) {
    $ids = New-Object 'System.Collections.Generic.HashSet[long]'
    $snap = Join-Path $dir "data\$topic\messages.json"
    if (Test-Path $snap) {
        try {
            $d = Get-Content $snap -Raw | ConvertFrom-Json
            foreach ($m in @($d)) { if ($null -ne $m) { [void]$ids.Add([long]$m.id) } }
        } catch { }
    }
    $jour = Join-Path $dir "data\$topic\messages.journal"
    if (Test-Path $jour) {
        foreach ($line in @(Get-Content $jour)) {
            if (-not "$line".Trim()) { continue }
            try { $m = "$line" | ConvertFrom-Json; [void]$ids.Add([long]$m.id) } catch { }
        }
    }
    $max = 0
    foreach ($i in $ids) { if ($i -gt $max) { $max = $i } }
    return [pscustomobject]@{ Count = $ids.Count; Last = $max }
}

# Stop-Process -Force ends the process at once, like kill -9: nothing is saved on the way out.
function Stop-Proc($p) {
    if ($p) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
}

# A path with spaces needs quotes in a Start-Process argument list.
function Q($s) { return '"' + $s + '"' }

function Start-Logged($exe, $argList, $outLog, $errLog, $workDir) {
    $params = @{
        FilePath = $exe
        ArgumentList = $argList
        RedirectStandardOutput = $outLog
        RedirectStandardError = $errLog
        PassThru = $true
        WindowStyle = "Hidden"
    }
    if ($workDir) { $params["WorkingDirectory"] = $workDir }
    return (Start-Process @params)
}

function Run-Logged($exe, [string[]]$argList, $inFile, $outLog, $errLog) {
    $p = Start-Process -FilePath $exe -ArgumentList $argList `
        -RedirectStandardInput $inFile -RedirectStandardOutput $outLog -RedirectStandardError $errLog `
        -PassThru -WindowStyle Hidden
    $p.WaitForExit(30000) | Out-Null
}

# The address the clients use on this machine.
function Client-Addr($proto, $port) {
    if ($proto -eq "http") { return "http://127.0.0.1:$port" }
    return "127.0.0.1:$port"
}

function Start-Broker($proto, $dir, $port, $logName) {
    $exe = Join-Path $Bin "lab4-$proto-broker.exe"
    $p = Start-Logged $exe @("-addr", "127.0.0.1:$port", "-data", (Q (Join-Path $dir "data")), "-tokens", (Q (Join-Path $dir "tokens.txt")), "-subscribers", (Q (Join-Path $dir "subscribers.txt"))) (Join-Path $dir "$logName.out.log") (Join-Path $dir "$logName.err.log") $null
    if ($proto -eq "http") { Wait-Http $port } else { Start-Sleep -Seconds 1 }
    return $p
}

# Starts a subscriber in $dir, where a named subscriber keeps its subscriber-<name>.state file.
# With $token the subscriber uses a subscriber account (the name may then be empty).
function Start-Sub($proto, $dir, $port, $logName, $topics, $name, $token = $null) {
    $a = @((Client-Addr $proto $port), $topics)
    if ($token) {
        $a += $(if ($name) { $name } else { "-" })
        $a += $token
    } elseif ($name) { $a += $name }
    return (Start-Logged (Join-Path $Bin "lab4-$proto-subscriber.exe") $a (Join-Path $dir "$logName.out.log") (Join-Path $dir "$logName.err.log") $dir)
}

# Runs "broker admin ..." on the files of the demo folder and returns its output as text.
function Admin-Run($proto, $dir, [string[]]$adminArgs) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    $out = & (Join-Path $Bin "lab4-$proto-broker.exe") admin -tokens (Join-Path $dir "tokens.txt") -subscribers (Join-Path $dir "subscribers.txt") -data (Join-Path $dir "data") @adminArgs 2>&1 | Out-String
    $ErrorActionPreference = $prev
    return $out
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

# One message. Returns the HTTP status (HTTP) or the publisher's output (gRPC).
function Publish-One($proto, $port, $topic, $token, $body, $dir) {
    if ($proto -eq "http") {
        return (Http-Post $port $topic $token ('{"sender":"x","body":"' + $body + '"}'))
    }
    $script:PubSeq++
    return (Grpc-Publish $port $topic "Phone" $token $body $dir ("pub-" + $script:PubSeq))
}

# True when the broker accepted the message (the result of Publish-One).
function Accepted($proto, $res) {
    if ($proto -eq "http") { return ("$res" -eq "202") }
    return ("$res" -match "Published id=")
}

function Count-Messages($log) {
    if (-not (Test-Path $log)) { return 0 }
    return @(Get-Content $log | Where-Object { $_ -match "^\[" }).Count
}

# ---------------------------------------------------------------- the demo

function Demo($proto) {
    $label = if ($proto -eq "http") { "HTTP" } else { "gRPC" }
    $port = if ($proto -eq "http") { $DemoHttpPort } else { $DemoGrpcPort }
    $dir = Join-Path $Work ("$proto-demo-" + (Get-Date -Format "HHmmss"))
    New-Item -ItemType Directory -Force $dir | Out-Null
    $tokFile = Join-Path $dir "tokens.txt"
    Write-Tokens $tokFile
    $addr = Client-Addr $proto $port
    $pubExe = Join-Path $Bin "lab4-$proto-publisher.exe"
    Info "=== $label demo on port $port ==="
    Info "work dir: $dir"

    $broker = Start-Broker $proto $dir $port "broker"
    $sub = Start-Sub $proto $dir $port "sub1" "grades" $null
    Start-Sleep -Seconds 1

    # Task 1: publish and deliver
    @("hello from the $label publisher 1", "hello from the $label publisher 2", "hello from the $label publisher 3") |
        Set-Content -Path (Join-Path $dir "pub1.in.txt") -Encoding ascii
    Run-Logged -exe $pubExe -argList @($addr, "grades", "Phone", "tok-phone") -inFile (Join-Path $dir "pub1.in.txt") -outLog (Join-Path $dir "pub1.out.log") -errLog (Join-Path $dir "pub1.err.log")
    Start-Sleep -Seconds 1
    Assert-Equal (Count-Messages (Join-Path $dir "sub1.out.log")) 3 "$label Task 1: subscriber received 3 messages"

    # Task 3: strangers
    $no = Publish-One $proto $port "grades" "" "no token" $dir
    $bad = Publish-One $proto $port "grades" "tok-bogus" "bad token" $dir
    $wrong = Publish-One $proto $port "news" "tok-phone" "wrong topic" $dir
    $valid = Publish-One $proto $port "grades" "tok-phone" "valid" $dir
    if ($proto -eq "http") {
        Assert-Equal $no 401 "$label Task 3: no token"
        Assert-Equal $bad 401 "$label Task 3: unknown token"
        Assert-Equal $wrong 403 "$label Task 3: wrong topic"
        Assert-Equal $valid 202 "$label Task 3: allowed token"
    } else {
        Assert-Contains $no "Unauthenticated" "$label Task 3: no token"
        Assert-Contains $bad "Unauthenticated" "$label Task 3: unknown token"
        Assert-Contains $wrong "PermissionDenied" "$label Task 3: wrong topic"
        Assert-Contains $valid "Published id=4" "$label Task 3: allowed token"
    }
    Start-Sleep -Seconds 1
    Stop-Proc $sub

    # tokens.txt is read on every publish: an edit applies at once, without a restart
    $live1 = Publish-One $proto $port "news" "tok-live-0001" "live 1" $dir
    & (Join-Path $Bin "lab4-$proto-broker.exe") admin -tokens $tokFile publishers add live news tok-live-0001 | Out-Null
    $live2 = Publish-One $proto $port "news" "tok-live-0001" "live 2" $dir
    & (Join-Path $Bin "lab4-$proto-broker.exe") admin -tokens $tokFile publishers remove live | Out-Null
    $live3 = Publish-One $proto $port "news" "tok-live-0001" "live 3" $dir
    if (Accepted $proto $live1) { Bad "$label tokens.txt: unknown token before the edit (was accepted)" } else { Ok "$label tokens.txt: token not in the file is refused" }
    if (Accepted $proto $live2) { Ok "$label tokens.txt: token added to the file works at once, no restart" } else { Bad "$label tokens.txt: added token still refused" }
    if (Accepted $proto $live3) { Bad "$label tokens.txt: removed token still works" } else { Ok "$label tokens.txt: token removed from the file is refused at once" }

    # one subscriber, several topics
    $subm = Start-Sub $proto $dir $port "subm" "news,sports" $null
    Start-Sleep -Seconds 1
    Publish-One $proto $port "news" "tok-teacher" "multi-news" $dir | Out-Null
    Publish-One $proto $port "sports" "tok-teacher" "multi-sports" $dir | Out-Null
    Start-Sleep -Seconds 1
    Stop-Proc $subm
    $submText = Get-Content (Join-Path $dir "subm.out.log") -Raw
    Assert-Contains $submText "[news] teacher: multi-news" "$label several topics: one subscriber got the news message"
    Assert-Contains $submText "[sports] teacher: multi-sports" "$label several topics: the same subscriber got the sports message"

    # an account (extension beyond the assignment): the broker keeps the position, so a session
    # without a state file also catches up. The admin command creates the account.
    Admin-Run $proto $dir @("subscribers", "add", "demo", "sports", "sub-demo-token-0001") | Out-Null
    Assert-Contains (Admin-Run $proto $dir @("subscribers", "list")) "demo" "$label accounts: the admin command created the account"
    $acc1 = Start-Sub $proto $dir $port "acc1" "sports" $null "sub-demo-token-0001"
    Wait-Log (Join-Path $dir "acc1.out.log") "resuming" 5 | Out-Null
    Stop-Proc $acc1
    Publish-One $proto $port "sports" "tok-teacher" "account 1 (session away)" $dir | Out-Null
    Publish-One $proto $port "sports" "tok-teacher" "account 2 (session away)" $dir | Out-Null
    $acc2 = Start-Sub $proto $dir $port "acc2" "sports" $null "sub-demo-token-0001"
    Wait-Log (Join-Path $dir "acc2.out.log") "account 2" 5 | Out-Null
    Start-Sleep -Seconds 1
    Stop-Proc $acc2
    $acc2Text = Get-Content (Join-Path $dir "acc2.out.log") -Raw
    Assert-Contains $acc2Text "account 1 (session away)" "$label accounts: missed message 1 delivered to the account"
    Assert-Contains $acc2Text "account 2 (session away)" "$label accounts: missed message 2 delivered to the account"
    $acc3 = Start-Sub $proto $dir $port "acc3" "sports" $null "sub-demo-token-0001"
    Wait-Log (Join-Path $dir "acc3.out.log") "resuming" 5 | Out-Null
    Start-Sleep -Seconds 1
    Stop-Proc $acc3
    Assert-Contains (Get-Content (Join-Path $dir "acc3.out.log") -Raw) "0 missed" "$label accounts: acknowledged messages are not sent again"
    $acc4 = Start-Sub $proto $dir $port "acc4" "sports" $null "sub-not-an-account"
    Start-Sleep -Seconds 1
    Stop-Proc $acc4
    $acc4Text = (Get-Content (Join-Path $dir "acc4.out.log") -Raw) + (Get-Content (Join-Path $dir "acc4.err.log") -Raw)
    if ($proto -eq "http") { Assert-Contains $acc4Text "401" "$label accounts: an unknown account token is refused" }
    else { Assert-Contains $acc4Text "Unauthenticated" "$label accounts: an unknown account token is refused" }

    # a named subscriber receives what was published while it was away
    $tab1 = Start-Sub $proto $dir $port "tab1" "alerts" "tab"
    Wait-Log (Join-Path $dir "tab1.out.log") "First start" 5 | Out-Null
    Stop-Proc $tab1
    Publish-One $proto $port "alerts" "tok-teacher" "alert 1 (subscriber away)" $dir | Out-Null
    Publish-One $proto $port "alerts" "tok-teacher" "alert 2 (subscriber away)" $dir | Out-Null
    $tab2 = Start-Sub $proto $dir $port "tab2" "alerts" "tab"
    Wait-Log (Join-Path $dir "tab2.out.log") "alert 2" 5 | Out-Null
    Stop-Proc $tab2
    $tab2Text = Get-Content (Join-Path $dir "tab2.out.log") -Raw
    Assert-Contains $tab2Text "alert 1 (subscriber away)" "$label resume: missed message 1 delivered after the subscriber came back"
    Assert-Contains $tab2Text "alert 2 (subscriber away)" "$label resume: missed message 2 delivered after the subscriber came back"
    # no name, no replay: an unnamed subscriber starts with new messages only
    $plain = Start-Sub $proto $dir $port "plain" "alerts" $null
    Start-Sleep -Seconds 1
    Stop-Proc $plain
    Assert-Equal (Count-Messages (Join-Path $dir "plain.out.log")) 0 "$label resume: an unnamed subscriber gets no old messages"
    # one more message while the named subscriber is away, then the broker crashes
    Publish-One $proto $port "alerts" "tok-teacher" "alert 3 (broker restarts)" $dir | Out-Null

    # Task 2: persistence. The broker is ended at once, so it cannot save anything on exit.
    $st = Topic-Stat $dir "grades"
    Assert-Equal $st.Count 4 "$label Task 2: 4 messages saved on disk before the crash"
    Info "Crashing the broker (Stop-Process -Force, like kill -9) ..."
    Stop-Proc $broker
    Start-Sleep -Milliseconds 500
    $broker = Start-Broker $proto $dir $port "broker-restart"
    $sub2 = Start-Sub $proto $dir $port "sub2" "grades" $null
    Start-Sleep -Seconds 1
    "after restart" | Set-Content -Path (Join-Path $dir "pub2.in.txt") -Encoding ascii
    Run-Logged -exe $pubExe -argList @($addr, "grades", "Phone", "tok-phone") -inFile (Join-Path $dir "pub2.in.txt") -outLog (Join-Path $dir "pub2.out.log") -errLog (Join-Path $dir "pub2.err.log")
    Start-Sleep -Seconds 1
    $st = Topic-Stat $dir "grades"
    Assert-Equal $st.Count 5 "$label Task 2: 5 messages saved after the restart"
    Assert-Equal $st.Last 5 "$label Task 2: next id is 5"
    Stop-Proc $sub2

    # the named subscriber comes back after the broker restart and still gets alert 3
    $tab3 = Start-Sub $proto $dir $port "tab3" "alerts" "tab"
    Wait-Log (Join-Path $dir "tab3.out.log") "alert 3" 5 | Out-Null
    Stop-Proc $tab3
    Assert-Contains (Get-Content (Join-Path $dir "tab3.out.log") -Raw) "alert 3 (broker restarts)" "$label resume: a message published before the crash reaches the subscriber after the restart"

    Info "--- subscriber (before restart) ---"; Get-Content (Join-Path $dir "sub1.out.log")
    Info "--- publisher ---"; Get-Content (Join-Path $dir "pub1.out.log")
    Info "--- one subscriber, topics news and sports ---"; Get-Content (Join-Path $dir "subm.out.log")
    Info "--- subscriber account 'demo', back after being away ---"; Get-Content (Join-Path $dir "acc2.out.log")
    Info "--- named subscriber 'tab', back after being away ---"; Get-Content (Join-Path $dir "tab2.out.log")
    Info "--- subscriber (after restart) ---"; Get-Content (Join-Path $dir "sub2.out.log")
    Info "--- named subscriber 'tab', back after the broker restart ---"; Get-Content (Join-Path $dir "tab3.out.log")
    Info "--- auth ---"
    if ($proto -eq "http") { "no-token=$no bad-token=$bad wrong-topic=$wrong allowed=$valid" }
    else { "$no".Trim(); "$bad".Trim(); "$wrong".Trim(); "$valid".Trim() }
    Info "logs: $dir"
    Stop-Proc $broker
    if ($script:Fails -eq 0) { Info "$label demo finished: all checks passed." } else { Info "$label demo finished with failures." }
}

# ---------------------------------------------------------------- commands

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
    foreach ($n in $BinNames) {
        $p = Join-Path $Bin "lab4-$n.exe"
        if (Test-Path $p) { Write-Host "  ok  $p" } else { Write-Host "  MISSING  $p" -ForegroundColor Red; $missing++ }
    }
    if ($missing -eq 0) {
        Ok "All six Lab 4 binaries are present."
        if (Bins-Stale) { Write-Host "  The Go sources are newer than the binaries: they are rebuilt on the next run (.\run-lab4.ps1 build does it now)." }
    } else { Bad "Some binaries are missing; run: .\run-lab4.ps1 build" }
}

function Command-Build {
    Ensure-Bins -Force
    Ok "Lab 4 binaries built in $Bin"
}

function Command-Broker {
    $proto = if ($P1 -eq "grpc") { "grpc" } else { "http" }
    $port = if ($proto -eq "grpc") { $GrpcPort } else { $HttpPort }
    $addr = if ($P2) { $P2 } else { "0.0.0.0:$port" }
    $dir = Join-Path $Work "$proto-broker"
    $data = Join-Path $dir "data"
    $tokens = if ($TokensOverride) { $TokensOverride } else { Join-Path $dir "tokens.txt" }
    $subs = Join-Path $dir "subscribers.txt"
    Ensure-Bins; Ensure-Config $tokens (Join-Path (Split-Path -Parent $tokens) "subscribers.txt")
    Info "Broker: $proto on $addr"
    Info "Data:   $data"
    Info "Tokens: $tokens (read on every publish: edit it while the broker runs)"
    Info "Accounts: $subs (subscriber accounts, optional, read at every use)"
    # A console child keeps the broker's stderr out of PowerShell's error stream.
    Start-Process -FilePath (Join-Path $Bin "lab4-$proto-broker.exe") -NoNewWindow -Wait -ArgumentList @(
        "-addr", "`"$addr`"", "-data", "`"$data`"", "-tokens", "`"$tokens`"", "-subscribers", "`"$subs`""
    )
}

# admin <http|grpc> <group> <command> [arguments]: edits the tokens and accounts files of
# the broker folder (publishers list/add/remove/grant/revoke/rotate, subscribers ...,
# topics). The running broker picks the change up at its next use of the file.
function Command-Admin {
    $proto = "$P1".ToLower()
    if ($proto -ne "http" -and $proto -ne "grpc") {
        Die "usage: .\run-lab4.ps1 admin <http|grpc> <group> <command> [arguments]   (for example: .\run-lab4.ps1 admin http publishers list)"
    }
    $dir = Join-Path $Work "$proto-broker"
    $data = Join-Path $dir "data"
    $subs = Join-Path $dir "subscribers.txt"
    $tokens = if ($TokensOverride) { $TokensOverride } else { Join-Path $dir "tokens.txt" }
    Ensure-Bins; Ensure-Config $tokens (Join-Path (Split-Path -Parent $tokens) "subscribers.txt")
    # Typed at a PowerShell prompt, grades,news arrives as a list that is joined with a
    # space; names and tokens never contain a space, so a space is turned back into a comma.
    $adminArgs = @()
    foreach ($a in @($P2, $P3, $P4, $P5) + @($ScriptArgs)) {
        if ($null -eq $a -or "$a" -eq "") { continue }
        $t = "$a".Trim() -replace '\s+', ','
        if ($t -eq "-full" -or ($t -eq "full" -and $adminArgs.Count -gt 0 -and $adminArgs[-1] -eq "list")) { $t = "--full" }
        $adminArgs += $t
    }
    $prev = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    & (Join-Path $Bin "lab4-$proto-broker.exe") admin -tokens $tokens -subscribers $subs -data $data @adminArgs
    $code = $LASTEXITCODE
    $ErrorActionPreference = $prev
    exit $code
}

# subscribe <http|grpc> <broker-url> [topic[,topic...]] [name] [account-token]
function Command-Subscribe {
    $proto = if ($P1) { $P1 } else { "http" }
    if (-not $P2) { Die "usage: .\run-lab4.ps1 subscribe <http|grpc> <broker-url> [topic[,topic...]] [name] [account-token]" }
    $url = $P2
    # Topics are separated by commas. Typed at a PowerShell prompt, grades,news arrives as a
    # list that is joined with a space, so both separators are accepted.
    $topic = if ($P3) { (($P3 -split '[,\s]+') | Where-Object { $_ }) -join "," } else { "grades" }
    Ensure-Bins
    $subArgs = @()
    if ($P5) {
        # a subscriber account: the broker keeps the position, so no state file is used
        $subArgs += $(if ($P4) { $P4 } else { "-" })
        $subArgs += $P5
        Write-Host "Subscriber account: the broker remembers the last message you acknowledged on each topic,"
        Write-Host "and the next start with the same token also receives what was published meanwhile."
    } elseif ($P4) {
        $subArgs += $P4
        Write-Host "Named subscriber '$P4': the last message of each topic is kept in .\subscriber-$P4.state,"
        Write-Host "and the next start with the same name also receives what was published meanwhile."
    }
    if ($proto -eq "grpc") {
        $url = $url -replace '^https?://',''
        & (Join-Path $Bin "lab4-grpc-subscriber.exe") $url $topic @subArgs
    } else {
        if ($url -notmatch '^https?://') { $url = "http://$url" }
        & (Join-Path $Bin "lab4-http-subscriber.exe") $url $topic @subArgs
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
        Write-Host "  1) Guided HTTP demo (all tasks, several topics, resume)"
        Write-Host "  2) Guided gRPC demo (all tasks, several topics, resume)"
        Write-Host "  3) Guided both demos"
        Write-Host "  4) Start HTTP broker (foreground)"
        Write-Host "  5) Start gRPC broker (foreground)"
        Write-Host "  6) Start a subscriber (one or more topics, optional name)"
        Write-Host "  7) Start a publisher"
        Write-Host "  8) Check setup"
        Write-Host "  9) Stop Lab 4 processes"
        Write-Host " 10) Show status"
        Write-Host "  0) Exit"
        $choice = Read-Host "Choose"
        switch ($choice) {
            "1" { Demo "http" }
            "2" { Demo "grpc" }
            "3" { Demo "http"; Demo "grpc" }
            "4" { Command-Broker }
            "5" { $P1 = "grpc"; Command-Broker }
            "6" {
                $P1 = Read-Host "Protocol [http/grpc] (http)"; if (-not $P1) { $P1 = "http" }
                $default = if ($P1 -eq "grpc") { "127.0.0.1:$GrpcPort" } else { "http://127.0.0.1:$HttpPort" }
                $P2 = Read-Host "Broker URL ($default)"; if (-not $P2) { $P2 = $default }
                $P3 = Read-Host "Topics, separated by commas (grades)"; if (-not $P3) { $P3 = "grades" }
                $P4 = Read-Host "Name, to receive what you missed while away (empty = none)"
                $P5 = Read-Host "Account token, from: admin <http|grpc> subscribers add <name> (empty = none)"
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
            "http" { Demo "http" }
            "grpc" { Demo "grpc" }
            "both" { Demo "http"; Demo "grpc" }
            default { Die "usage: .\run-lab4.ps1 demo [http|grpc|both]" }
        }
        if ($script:Fails -ne 0) { exit 1 }
    }
    "broker" { Command-Broker }
    "admin" { Command-Admin }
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
        if ($Self -match '(?i)(powershell|pwsh)(\.exe)?$') { Get-Content $MyInvocation.MyCommand.Path | Select-Object -First 32 }
        else { Info "usage: .\run-lab4.exe [demo http|grpc|both | broker|admin|subscribe|publish|check|build|stop|status]" }
    }
    default { Die "unknown command: $Command (try: .\run-lab4.ps1 help)" }
}
