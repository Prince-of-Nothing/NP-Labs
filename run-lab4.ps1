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
#   .\run-lab4.ps1 publish http http://127.0.0.1:8080 grades Phone phone_Phn7kR2wZa3B
#
<<<<<<< Updated upstream
# The Android/phone runner is run-lab4.sh.
=======
# A subscriber can follow several topics, and a named subscriber also receives the
# messages it missed while it was away:
#   .\run-lab4.ps1 subscribe http http://127.0.0.1:8080 grades,news
#   .\run-lab4.ps1 subscribe http http://127.0.0.1:8080 grades,news phone
#
# Extension beyond the assignment: subscriber accounts and the admin commands.
#   .\run-lab4.ps1 topic http          new topic, with its publisher, token and user (menu option 11)
#   .\run-lab4.ps1 admin http publishers list               (the ids of the publishers)
#   .\run-lab4.ps1 admin http publishers add grades,news    (prints the new token and its id, once)
#   .\run-lab4.ps1 admin http subscribers add grades,news   (prints the account's token and id, once)
#   .\run-lab4.ps1 subscribe http http://127.0.0.1:8080 grades,news bob <account-token>
# The admin commands edit tokens.txt and subscribers.txt of the broker folder (no network
# interface), the running broker reads both files again at every use.
#
# Other commands: check, build (always rebuilds), stop, status.
# run-lab4.exe is a small launcher that starts this script, so the exe and the
# script can never differ. The Linux, macOS and phone runner is run-lab4.sh.
>>>>>>> Stashed changes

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
<<<<<<< Updated upstream
        "tok-teacher teacher grades,news",
        "tok-phone phone grades",
        "tok-cs cs csharpcheck"
    ) | Set-Content -Path (Join-Path $dir "tokens.txt") -Encoding ascii
=======
        "teacher_Tch9xQ2mLpR4 grades,news,sports,alerts",
        "phone_Phn7kR2wZa3B grades",
        "cs_Cs5rT8vNq2Wx csharpcheck"
    ) | Set-Content -Path $file -Encoding ascii
    # the tokens are stored as hashes, the same as "broker admin publishers hash" does
    & (Join-Path $Bin "lab4-http-broker.exe") admin -tokens $file publishers hash | Out-Null
>>>>>>> Stashed changes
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

<<<<<<< Updated upstream
    $in1 = Join-Path $dir "pub1.in.txt"
    @("hello from the gRPC publisher 1", "hello from the gRPC publisher 2", "hello from the gRPC publisher 3") |
        Set-Content -Path $in1 -Encoding ascii
    Run-Logged -exe (Join-Path $Bin "lab4-grpc-publisher.exe") -argList @("127.0.0.1:$DemoGrpcPort", "grades", "Phone", "tok-phone") -inFile $in1 -outLog (Join-Path $dir "pub1.out.log") -errLog (Join-Path $dir "pub1.err.log")
=======
    # Task 1: publish and deliver
    @("hello from the $label publisher 1", "hello from the $label publisher 2", "hello from the $label publisher 3") |
        Set-Content -Path (Join-Path $dir "pub1.in.txt") -Encoding ascii
    Run-Logged -exe $pubExe -argList @($addr, "grades", "Phone", "phone_Phn7kR2wZa3B") -inFile (Join-Path $dir "pub1.in.txt") -outLog (Join-Path $dir "pub1.out.log") -errLog (Join-Path $dir "pub1.err.log")
>>>>>>> Stashed changes
    Start-Sleep -Seconds 1

<<<<<<< Updated upstream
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

=======
    # Task 3: strangers
    $no = Publish-One $proto $port "grades" "" "no token" $dir
    $bad = Publish-One $proto $port "grades" "tok-bogus" "bad token" $dir
    $wrong = Publish-One $proto $port "news" "phone_Phn7kR2wZa3B" "wrong topic" $dir
    $valid = Publish-One $proto $port "grades" "phone_Phn7kR2wZa3B" "valid" $dir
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
>>>>>>> Stashed changes
    Stop-Proc $sub
    $data = Join-Path $dir "data\grades\messages.json"
    $before = Json-Count $data
    Assert-Equal $before 4 "gRPC Task 2: 4 messages persisted before restart"

<<<<<<< Updated upstream
=======
    # tokens.txt is read on every publish: an edit applies at once, without a restart
    $live1 = Publish-One $proto $port "news" "tok-live-0001" "live 1" $dir
    $liveOut = & (Join-Path $Bin "lab4-$proto-broker.exe") admin -tokens $tokFile publishers add news tok-live-0001 | Out-String
    $liveId = if ($liveOut -match 'id-[0-9a-f]{16}') { $Matches[0] } else { "no-id" }
    $live2 = Publish-One $proto $port "news" "tok-live-0001" "live 2" $dir
    & (Join-Path $Bin "lab4-$proto-broker.exe") admin -tokens $tokFile publishers remove $liveId | Out-Null
    $live3 = Publish-One $proto $port "news" "tok-live-0001" "live 3" $dir
    if (Accepted $proto $live1) { Bad "$label tokens.txt: unknown token before the edit (was accepted)" } else { Ok "$label tokens.txt: token not in the file is refused" }
    if (Accepted $proto $live2) { Ok "$label tokens.txt: token added to the file works at once, no restart" } else { Bad "$label tokens.txt: added token still refused" }
    if (Accepted $proto $live3) { Bad "$label tokens.txt: removed token still works" } else { Ok "$label tokens.txt: token removed from the file is refused at once" }

    # one subscriber, several topics
    $subm = Start-Sub $proto $dir $port "subm" "news,sports" $null
    Start-Sleep -Seconds 1
    Publish-One $proto $port "news" "teacher_Tch9xQ2mLpR4" "multi-news" $dir | Out-Null
    Publish-One $proto $port "sports" "teacher_Tch9xQ2mLpR4" "multi-sports" $dir | Out-Null
    Start-Sleep -Seconds 1
    Stop-Proc $subm
    $submText = Get-Content (Join-Path $dir "subm.out.log") -Raw
    # the sender is shown by its id (the lines hold no names)
    Assert-Equal ([regex]::Matches($submText, '(?m)^\[news\] id-[0-9a-f]{16}: multi-news').Count) 1 "$label several topics: one subscriber got the news message"
    Assert-Equal ([regex]::Matches($submText, '(?m)^\[sports\] id-[0-9a-f]{16}: multi-sports').Count) 1 "$label several topics: the same subscriber got the sports message"

    # an account (extension beyond the assignment): the broker keeps the position, so a session
    # without a state file also catches up. The admin command creates the account.
    $demoOut = Admin-Run $proto $dir @("subscribers", "add", "sports", "sub-demo-token-0001")
    $demoId = if ($demoOut -match 'id-[0-9a-f]{16}') { $Matches[0] } else { "no-id" }
    Assert-Contains (Admin-Run $proto $dir @("subscribers", "list")) $demoId "$label accounts: the admin command created the account"
    $acc1 = Start-Sub $proto $dir $port "acc1" "sports" $null "sub-demo-token-0001"
    Wait-Log (Join-Path $dir "acc1.out.log") "resuming" 5 | Out-Null
    Stop-Proc $acc1
    Publish-One $proto $port "sports" "teacher_Tch9xQ2mLpR4" "account 1 (session away)" $dir | Out-Null
    Publish-One $proto $port "sports" "teacher_Tch9xQ2mLpR4" "account 2 (session away)" $dir | Out-Null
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
    Publish-One $proto $port "alerts" "teacher_Tch9xQ2mLpR4" "alert 1 (subscriber away)" $dir | Out-Null
    Publish-One $proto $port "alerts" "teacher_Tch9xQ2mLpR4" "alert 2 (subscriber away)" $dir | Out-Null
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
    Publish-One $proto $port "alerts" "teacher_Tch9xQ2mLpR4" "alert 3 (broker restarts)" $dir | Out-Null

    # Task 2: persistence. The broker is ended at once, so it cannot save anything on exit.
    $st = Topic-Stat $dir "grades"
    Assert-Equal $st.Count 4 "$label Task 2: 4 messages saved on disk before the crash"
    Info "Crashing the broker (Stop-Process -Force, like kill -9) ..."
>>>>>>> Stashed changes
    Stop-Proc $broker
    $broker = Start-Logged $binPath @("-addr", "127.0.0.1:$DemoGrpcPort", "-data", (Join-Path $dir "data"), "-tokens", (Join-Path $dir "tokens.txt")) (Join-Path $dir "broker-restart.out.log") (Join-Path $dir "broker-restart.err.log")
    Start-Sleep -Seconds 1
<<<<<<< Updated upstream
    $sub2 = Start-Logged $subPath @("127.0.0.1:$DemoGrpcPort", "grades") (Join-Path $dir "sub2.out.log") (Join-Path $dir "sub2.err.log")
=======
    "after restart" | Set-Content -Path (Join-Path $dir "pub2.in.txt") -Encoding ascii
    Run-Logged -exe $pubExe -argList @($addr, "grades", "Phone", "phone_Phn7kR2wZa3B") -inFile (Join-Path $dir "pub2.in.txt") -outLog (Join-Path $dir "pub2.out.log") -errLog (Join-Path $dir "pub2.err.log")
>>>>>>> Stashed changes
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
    $openReg = $false
    if ($P2 -eq "true" -or $P2 -eq "open-reg" -or $P2 -eq "open-registration") {
        $openReg = $true
        $addr = "0.0.0.0:$port"
    } else {
        $addr = if ($P2) { $P2 } else { "0.0.0.0:$port" }
    }
    $dir = Join-Path $Work "$proto-broker"
    $data = Join-Path $dir "data"
    $tokens = Join-Path $dir "tokens.txt"
    Ensure-Bins; Write-Tokens $dir
    Info "Broker: $proto on $addr"
    Info "Data:   $data"
<<<<<<< Updated upstream
    Info "Tokens: $tokens"
    # A console child keeps the broker's stderr out of PowerShell's error stream under ps2exe.
    Start-Process -FilePath (Join-Path $Bin "lab4-$proto-broker.exe") -NoNewWindow -Wait -ArgumentList @(
        "-addr", "`"$addr`"", "-data", "`"$data`"", "-tokens", "`"$tokens`""
    )
}

=======
    Info "Tokens: $tokens (read on every publish: edit it while the broker runs)"
    Info "Accounts: $subs (subscriber accounts, optional, read at every use)"
    if ($openReg) { Info "Interactive endpoints: ENABLED (-open-registration)" }
    # A console child keeps the broker's stderr out of PowerShell's error stream.
    $args = @("-addr", "`"$addr`"", "-data", "`"$data`"", "-tokens", "`"$tokens`"", "-subscribers", "`"$subs`"")
    if ($openReg) { $args += "-open-registration" }
    Start-Process -FilePath (Join-Path $Bin "lab4-$proto-broker.exe") -NoNewWindow -Wait -ArgumentList $args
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

# ---------------------------------------------------------------- new topic

# Asks until the answer matches the pattern. Enter alone gives "".
function Ask-Value($prompt, $pattern, $rule) {
    while ($true) {
        $v = "$(Read-Host $prompt)".Trim()
        if (-not $v -or $v -cmatch $pattern) { return $v }
        Write-Host $rule
    }
}

function Ask-Token($who) {
    return (Ask-Value "Token for $who (empty = make one)" '^[A-Za-z0-9._~+/=-]{8,128}$' "A token is 8 to 128 characters (letters, digits and . _ ~ + / = -), without spaces.")
}

function Ask-Yes($prompt) { return "$(Read-Host "$prompt [y/N]")".Trim() -match '^(y|yes)$' }

# Runs "broker admin ..." on the broker folder's files. Returns its output, or $null after
# showing the error.
function Invoke-Admin($proto, $dir, $tokens, [string[]]$adminArgs) {
    $prev = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    $out = & (Join-Path $Bin "lab4-$proto-broker.exe") admin -tokens $tokens -subscribers (Join-Path $dir "subscribers.txt") -data (Join-Path $dir "data") @adminArgs | Out-String
    $code = $LASTEXITCODE
    $ErrorActionPreference = $prev
    if ($code -ne 0) { Write-Host $out.Trim() -ForegroundColor Red; return $null }
    return $out
}

# True when the output of "publishers list" or "subscribers list" has a row for the name.
function Test-Listed($list, $name) {
    return [bool](($list -split "`r?`n" | Select-Object -Skip 1) | Where-Object { ($_ -split '\s+')[0] -ceq $name })
}

# Adds the topics to a publisher or account. When it does not exist yet, it is added ($ref is then
# "new" and not used). When it exists, $ref is its id: the topics are granted to it, and with $renew it
# gets a new token, which gives it a new id. Returns an object with the Id and the Token to give to the
# person (Token is "" when an existing entry keeps its token), or $null on an error.
function Set-Entry($proto, $dir, $tokens, $group, $ref, $topics, $token, $exists, $renew) {
    if ($exists) {
        if ($null -eq (Invoke-Admin $proto $dir $tokens @($group, "grant", $ref, $topics))) { return $null }
        if (-not $renew) { return [pscustomobject]@{ Id = $ref; Token = "" } }
        $out = Invoke-Admin $proto $dir $tokens @($group, "rotate", $ref)
    } else {
        $a = @($group, "add", $topics)
        if ($token) { $a += $token }
        $out = Invoke-Admin $proto $dir $tokens $a
    }
    if ($null -eq $out) { return $null }
    $id = $ref
    if ($out -match 'id-[0-9a-f]{16}') { $id = $Matches[0] }
    $made = $token
    if ($out -match '(?m)^Token:\s*(\S+)') { $made = $Matches[1] }
    return [pscustomobject]@{ Id = $id; Token = $made }
}

# topic [http|grpc]: one guided step for a new topic. It lets a publisher (with a token) publish
# to it and, if wanted, makes an account (with a token) that reads it. It edits the same files as
# the broker that this runner starts, so a running broker uses them at once. The files hold no
# names: a publisher or an account is named by its id, which "publishers list" shows.
# All questions come first: cancelling changes nothing.
function Command-Topic {
    $proto = "$P1".ToLower()
    if (-not $proto) { $proto = "$(Read-Host 'Protocol [http/grpc] (http)')".Trim().ToLower() }
    if (-not $proto) { $proto = "http" }
    if ($proto -ne "http" -and $proto -ne "grpc") { Write-Host "The protocol is http or grpc."; return }
    $dir = Join-Path $Work "$proto-broker"
    $tokens = if ($TokensOverride) { $TokensOverride } else { Join-Path $dir "tokens.txt" }
    Ensure-Bins; Ensure-Config $tokens (Join-Path (Split-Path -Parent $tokens) "subscribers.txt")

    $idPattern = '^(new|id-[0-9a-f]{16})?$'
    $idRule = "Type new, or an id such as id-0123456789abcdef (see the list)."
    $topic = Ask-Value "New topic name (empty = cancel)" '^[A-Za-z0-9_-]{1,64}$' "Use 1 to 64 letters, digits, '-' or '_'."
    if (-not $topic) { return }
    $pubRef = Ask-Value "Publisher: new, or the id of one that exists (empty = cancel)" $idPattern $idRule
    if (-not $pubRef) { return }
    $pubToken = ""; $pubRenew = $false; $pubExists = $false
    if ($pubRef -eq "new") {
        $pubToken = Ask-Token "the new publisher"
    } else {
        $list = Invoke-Admin $proto $dir $tokens @("publishers", "list")
        if ($null -eq $list) { return }
        if (-not (Test-Listed $list $pubRef)) { Write-Host "No publisher $pubRef in the list."; return }
        $pubExists = $true
        Write-Host "$pubRef already exists: the topic is added to it."
        $pubRenew = Ask-Yes "Make a new token for $pubRef (if you forgot it; the old one stops working)?"
    }
    $pubTopics = $topic
    if (Ask-Yes "May this publisher also create other new topics just by publishing to them?") { $pubTopics = "$topic,*" }

    $userRef = Ask-Value "Account: new, the id of one that exists, or empty for none" $idPattern $idRule
    $userToken = ""; $userRenew = $false; $userExists = $false
    if ($userRef -eq "new") {
        $userToken = Ask-Token "the new account"
    } elseif ($userRef) {
        $list = Invoke-Admin $proto $dir $tokens @("subscribers", "list")
        if ($null -eq $list) { return }
        if (-not (Test-Listed $list $userRef)) { Write-Host "No account $userRef in the list."; return }
        $userExists = $true
        Write-Host "$userRef already exists: the topic is added to it."
        $userRenew = Ask-Yes "Make a new token for $userRef (if you forgot it; the old one stops working)?"
    }

    $pubEntry = Set-Entry $proto $dir $tokens "publishers" $pubRef $pubTopics $pubToken $pubExists $pubRenew
    if ($null -eq $pubEntry) { return }
    $pubId = $pubEntry.Id; $pubToken = $pubEntry.Token
    if ($userRef) {
        $userEntry = Set-Entry $proto $dir $tokens "subscribers" $userRef $topic $userToken $userExists $userRenew
        if ($null -eq $userEntry) { return }
        $userId = $userEntry.Id; $userToken = $userEntry.Token
    }

    $url = if ($proto -eq "grpc") { "127.0.0.1:$GrpcPort" } else { "http://127.0.0.1:$HttpPort" }
    $pubShown = if ($pubToken) { $pubToken } else { "<its token>" }
    $userShown = if ($userToken) { $userToken } else { "<its token>" }
    Write-Host ""
    Info "Topic '$topic' is ready. A running $proto broker uses this at once, no restart."
    Info "The topic itself appears with its first message."
    Write-Host "  Publisher: $pubId   token: $(if ($pubToken) { $pubToken } else { 'unchanged' })"
    if ($userRef) { Write-Host "  Account:   $userId   token: $(if ($userToken) { $userToken } else { 'unchanged' })" }
    Write-Host "  Copy new tokens now: the files keep only their hashes."
    if ($userRef) {
        Write-Host "Start the account first, in a second window:"
        Write-Host "  .\run-lab4.cmd subscribe $proto $url $topic - $userShown"
    }
    Write-Host "Publisher:"
    Write-Host "  .\run-lab4.cmd publish $proto $url $topic $pubId $pubShown"
    if ($pubToken -and (Ask-Yes "Start this publisher here now (the broker must be running, option 4 or 5)?")) {
        $P1 = $proto; $P2 = $url; $P3 = $topic; $P4 = $pubId; $P5 = $pubToken
        Command-Publish
    }
}

# subscribe <http|grpc> <broker-url> [topic[,topic...]] [name] [account-token]
>>>>>>> Stashed changes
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
    $token = if ($P5) { $P5 } else { "phone_Phn7kR2wZa3B" }
    Ensure-Bins
    if ($proto -eq "grpc") {
        $url = $url -replace '^https?://',''
        & (Join-Path $Bin "lab4-grpc-publisher.exe") $url $topic $sender $token
    } else {
        if ($url -notmatch '^https?://') { $url = "http://$url" }
        & (Join-Path $Bin "lab4-http-publisher.exe") $url $topic $sender $token
    }
}

function Command-Interactive-Subscribe {
    $proto = Read-Host "Protocol [http/grpc] (http)"; if (-not $proto) { $proto = "http" }
    $default = if ($proto -eq "grpc") { "127.0.0.1:$GrpcPort" } else { "http://127.0.0.1:$HttpPort" }
    $url = Read-Host "Broker URL ($default)"; if (-not $url) { $url = $default }
    $topic = Read-Host "Topics, separated by commas (grades)"; if (-not $topic) { $topic = "grades" }
    $name = Read-Host "Name (for state file) or - for none (empty = none)"
    $token = Read-Host "Account token, from: admin <http|grpc> subscribers add (empty = none)"
    $interactive = Read-Host "Start in interactive mode (-interactive)? [y/N]"; $interactive = $interactive -match '^(y|yes)$'
    Ensure-Bins
    $subArgs = @()
    if ($token) { $subArgs += $(if ($name) { $name } else { "-" }); $subArgs += $token }
    elseif ($name) { $subArgs += $name }
    if ($interactive) { $subArgs += "-interactive" }
    Write-Host "Starting interactive subscriber. Slash commands: /sub <topic>, /unsub <topic>, /topics, /quit"
    if ($proto -eq "grpc") {
        $url = $url -replace '^https?://',''
        & (Join-Path $Bin "lab4-grpc-subscriber.exe") $url $topic @subArgs
    } else {
        if ($url -notmatch '^https?://') { $url = "http://$url" }
        & (Join-Path $Bin "lab4-http-subscriber.exe") $url $topic @subArgs
    }
}

function Command-Interactive-Publish {
    $proto = Read-Host "Protocol [http/grpc] (http)"; if (-not $proto) { $proto = "http" }
    $default = if ($proto -eq "grpc") { "127.0.0.1:$GrpcPort" } else { "http://127.0.0.1:$HttpPort" }
    $url = Read-Host "Broker URL ($default)"; if (-not $url) { $url = $default }
    $topic = Read-Host "Topic (grades)"; if (-not $topic) { $topic = "grades" }
    $sender = Read-Host "Sender (Phone)"; if (-not $sender) { $sender = "Phone" }
    $token = Read-Host "Token (phone_Phn7kR2wZa3B)"; if (-not $token) { $token = "phone_Phn7kR2wZa3B" }
    $interactive = Read-Host "Start in interactive mode (-interactive)? [y/N]"; $interactive = $interactive -match '^(y|yes)$'
    Ensure-Bins
    $pubArgs = @($topic, $sender, $token)
    if ($interactive) { $pubArgs += "-interactive" }
    Write-Host "Starting interactive publisher. Slash commands: /enter <topic>, /leave <topic>, /use <topic>, /topics, /login <token>, /quit"
    if ($proto -eq "grpc") {
        $url = $url -replace '^https?://',''
        & (Join-Path $Bin "lab4-grpc-publisher.exe") $url @pubArgs
    } else {
        if ($url -notmatch '^https?://') { $url = "http://$url" }
        & (Join-Path $Bin "lab4-http-publisher.exe") $url @pubArgs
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
<<<<<<< Updated upstream
        Write-Host "  6) Start a subscriber"
=======
        Write-Host "  6) Start a subscriber (one or more topics, optional name or account token)"
>>>>>>> Stashed changes
        Write-Host "  7) Start a publisher"
        Write-Host "  8) Check setup"
        Write-Host "  9) Stop Lab 4 processes"
        Write-Host " 10) Show status"
        Write-Host " 11) New topic, with its publisher, token and user"
        Write-Host " 12) Start HTTP broker with -open-registration (interactive endpoints)"
        Write-Host " 13) Start gRPC broker with -open-registration (interactive endpoints)"
        Write-Host " 14) Start interactive subscriber (-interactive flag)"
        Write-Host " 15) Start interactive publisher (-interactive flag)"
        Write-Host "  0) Exit"
        # the answers of the last choice must not become the arguments of this one
        $P1 = ""; $P2 = ""; $P3 = ""; $P4 = ""; $P5 = ""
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
<<<<<<< Updated upstream
                $P3 = Read-Host "Topic (grades)"; if (-not $P3) { $P3 = "grades" }
=======
                $P3 = Read-Host "Topics, separated by commas (grades)"; if (-not $P3) { $P3 = "grades" }
                $P4 = Read-Host "Name, to receive what you missed while away (empty = none)"
                $P5 = Read-Host "Account token, from: admin <http|grpc> subscribers add (empty = none)"
>>>>>>> Stashed changes
                Command-Subscribe
            }
            "7" {
                $P1 = Read-Host "Protocol [http/grpc] (http)"; if (-not $P1) { $P1 = "http" }
                $default = if ($P1 -eq "grpc") { "127.0.0.1:$GrpcPort" } else { "http://127.0.0.1:$HttpPort" }
                $P2 = Read-Host "Broker URL ($default)"; if (-not $P2) { $P2 = $default }
                $P3 = Read-Host "Topic (grades)"; if (-not $P3) { $P3 = "grades" }
                $P4 = Read-Host "Sender (Phone)"; if (-not $P4) { $P4 = "Phone" }
                $P5 = Read-Host "Token (phone_Phn7kR2wZa3B)"; if (-not $P5) { $P5 = "phone_Phn7kR2wZa3B" }
                Command-Publish
            }
            "8" { Command-Check }
            "9" { Command-Stop }
            "10" { Command-Status }
            "11" { Command-Topic }
            "12" { $P1 = "http"; $P2 = "true"; Command-Broker }
            "13" { $P1 = "grpc"; $P2 = "true"; Command-Broker }
            "14" { Command-Interactive-Subscribe }
            "15" { Command-Interactive-Publish }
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
<<<<<<< Updated upstream
=======
    "admin" { Command-Admin }
    "topic" { Command-Topic }
>>>>>>> Stashed changes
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
