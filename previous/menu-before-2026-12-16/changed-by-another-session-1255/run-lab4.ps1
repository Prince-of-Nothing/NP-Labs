# Lab 4 runner for Windows (Windows PowerShell 5.1 or PowerShell 7): three commands, one for each
# program of the lab.
#
#   .\run-lab4.ps1 broker        the broker, in this window until Ctrl+C
#   .\run-lab4.ps1 subscriber    a prompt: /register or /login, then /subscribe "topic"
#   .\run-lab4.ps1 publisher     a prompt: /register or /login, then /create_topic, /publish, ...
#
# The HTTP and the gRPC broker can share one folder (%USERPROFILE%\lab4-data by default): then they have the
# same accounts, topics and messages. The subscriber and the publisher find the broker that is running, HTTP
# or gRPC. ".\run-lab4.ps1 <command> --help" lists the options. The first run of a command builds the program
# it needs into dist\windows-<processor>: the clients need Go 1.26 or later, the broker needs the .NET SDK 10.
# In a console the runner asks step by step. With no command it asks which program to run; the broker asks its
# protocol and port (unless -p and -a are given); a client asks the protocol and the port of its broker (unless -b
# is given). Redirected input (a script, a pipe) gets no questions and the defaults. When no broker answers, the
# client's prompt still starts, and /port N at the prompt sets the port of the broker.
# The options are read from $args, so no parameter block is declared here (run-lab4.cmd passes everything through).

$Repo = $PSScriptRoot

function Say([string]$text) { Write-Host $text }

function Die([string]$text) {
    Write-Host "ERROR $text" -ForegroundColor Red
    exit 1
}

function Show-Usage {
    @'
Lab 4 runner: three commands.

  .\run-lab4.ps1 broker       [-p http|grpc] [-a HOST:PORT] [-d FOLDER]
  .\run-lab4.ps1 subscriber   [-b BROKER] [-p http|grpc]
  .\run-lab4.ps1 publisher    [-b BROKER] [-p http|grpc]

  .\run-lab4.ps1 <command> --help    the options of one command, with their defaults
  .\run-lab4.ps1                     in a console: asks step by step what to run
'@ | Write-Host
}

function Show-Help([string]$command) {
    switch ($command) {
        'broker' {
@'
broker: runs a Lab 4 broker in this window. Ctrl+C stops it.

  -p, --proto http|grpc   the protocol. In a console the runner asks for it when this option is missing
                          (default http).
  -a, --addr HOST:PORT    where the broker listens. In a console the runner asks for the port when this
                          option is missing (default 8080 for http, 5000 for grpc). The address is then
                          localhost for http and every address (0.0.0.0) for grpc, so other devices can
                          connect. 0.0.0.0:8080 lets other devices connect to http too. On Windows an HTTP
                          broker on anything but localhost needs an Administrator window.
  -d, --data FOLDER       the broker's folder: the accounts, topics, subscriptions and messages (lab4.db),
                          and the sample files tokens.txt and subscribers.txt. The default is
                          %USERPROFILE%\lab4-data. An http broker and a grpc broker on the same folder share
                          everything.

On the first run the folder gets the sample files of the lab (Lab4\*.example.txt). tokens.txt is read
again at every publish, so it can be edited while the broker runs.
'@ | Write-Host
        }
        'subscriber' {
@'
subscriber: a prompt for a subscriber. Ctrl+C, or /exit, stops it.

  -b, --broker BROKER     the broker: HOST:PORT, http://HOST:PORT or grpc://HOST:PORT. Without it the
                          program looks for a broker at localhost:8080 (http), then localhost:5000 (grpc),
                          and uses the first one that answers. If none answers, the prompt still starts: set
                          the port with /port N before logging in. Use localhost, the name the default broker
                          listens on: an http broker does not answer to 127.0.0.1 then.
  -p, --proto http|grpc   use this protocol only: with -b HOST:PORT, or at the default port

/port N                 before login: the broker at localhost:N (HTTP or gRPC, found by itself)
Start with /register "name" "password" (a new account) or /login "name" "password". Then:
  /subscribe "topic"      receive the messages of a topic. The messages missed since the last one
                          received come first, at the next login.
  /unsubscribe "topic"    stop receiving a topic
  /help                   the commands
'@ | Write-Host
        }
        'publisher' {
@'
publisher: a prompt for a publisher. Ctrl+C, or /exit, stops it.

  -b, --broker BROKER     the broker: HOST:PORT, http://HOST:PORT or grpc://HOST:PORT. Without it the
                          program looks for a broker at localhost:8080 (http), then localhost:5000 (grpc),
                          and uses the first one that answers. If none answers, the prompt still starts: set
                          the port with /port N before logging in. Use localhost, the name the default broker
                          listens on: an http broker does not answer to 127.0.0.1 then.
  -p, --proto http|grpc   use this protocol only: with -b HOST:PORT, or at the default port

/port N                 before login: the broker at localhost:N (HTTP or gRPC, found by itself)
Start with /register "name" "password" (a new account) or /login "name" "password". Then:
  /create_topic "topic" "password"            make a topic (topics cannot be deleted)
  /authentificate_topic "topic" "password"    give the password of a topic, to publish to it
  /publish "topic" "message"                  publish one message
  /publish_focus "topic"                      every line typed is published to the topic until /exit,
                                              which then leaves focus mode
  /help                                       the commands
'@ | Write-Host
        }
    }
}

function Get-Processor {
    if ($env:PROCESSOR_ARCHITECTURE -eq 'ARM64') { return 'arm64' }
    return 'amd64'
}

# True for a port number from 1 to 65535.
function Test-Port([string]$text) {
    $port = 0
    return ([int]::TryParse($text, [ref]$port) -and $port -ge 1 -and $port -le 65535)
}

# Asks step by step which program to run, until the answer is broker, subscriber or publisher (or quit).
function Read-Command {
    Say 'Lab 4 runner. What do you want to start?'
    Say '  1) broker     the broker: the server, in this window until Ctrl+C'
    Say '  2) subscriber a prompt for a subscriber: it receives the messages of topics'
    Say '  3) publisher  a prompt for a publisher: it publishes messages to topics'
    Say '   h) help      show this list again'
    Say '   q) quit      stop'
    while ($true) {
        $answer = (Read-Host 'Type 1, 2, 3, h or q').Trim().ToLower()
        if ($answer -in '1', 'broker') { return 'broker' }
        if ($answer -in '2', 'subscriber') { return 'subscriber' }
        if ($answer -in '3', 'publisher') { return 'publisher' }
        if ($answer -in 'h', 'help') {
            Say '  1) broker     the broker: the server, in this window until Ctrl+C'
            Say '  2) subscriber a prompt for a subscriber: it receives the messages of topics'
            Say '  3) publisher  a prompt for a publisher: it publishes messages to topics'
            Say '   h) help      show this list again'
            Say '   q) quit      stop'
            continue
        }
        if ($answer -in 'quit', 'exit', 'q') { exit 0 }
        Say "  '$answer' is not a choice here: type 1, 2, 3, h or q"
    }
}

# Reads the options of one command. Returns a hashtable with Proto, Addr, Data and Broker. For a client, Proto is
# '' unless -p is given, and Broker is one address, or the two default addresses (HTTP first, then gRPC).
function Parse-Options([string]$command, [object[]]$options) {
    $values = @{ Proto = ''; Addr = ''; Data = ''; Broker = '' }
    for ($i = 0; $i -lt $options.Count; $i++) {
        $opt = [string]$options[$i]
        if ($opt -eq '-h' -or $opt -eq '--help') { Show-Help $command; exit 0 }
        $name = switch ($opt) {
            { $_ -in '-p', '--proto' } { 'Proto' }
            { $_ -in '-a', '--addr' } { 'Addr' }
            { $_ -in '-d', '--data' } { 'Data' }
            { $_ -in '-b', '--broker' } { 'Broker' }
            default { $null }
        }
        if ($null -eq $name) { Die "unknown option '$opt' for $command (.\run-lab4.ps1 $command --help lists the options)" }
        if ($i + 1 -ge $options.Count) { Die "$opt needs a value (.\run-lab4.ps1 $command --help lists the options)" }
        $value = [string]$options[$i + 1]
        $i++
        if ($name -in 'Addr', 'Data' -and $command -ne 'broker') {
            Die "$opt is an option of the broker; $command takes -b BROKER"
        }
        if ($name -eq 'Broker' -and $command -eq 'broker') {
            Die "$opt is an option of subscriber and publisher; the broker takes -a HOST:PORT"
        }
        $values[$name] = $value
    }
    if ($values.Proto -notin '', 'http', 'grpc') {
        Die "the protocol must be http or grpc, not '$($values.Proto)'"
    }
    # In a console the broker asks for its protocol and port, unless -p and -a are given. Redirected input gets the defaults.
    if ($command -eq 'broker' -and (-not [Console]::IsInputRedirected)) {
        if ($values.Proto -eq '') {
            $answer = (Read-Host 'Protocol, http or grpc [http]').Trim()
            if ($answer -eq '') { $answer = 'http' }
            if ($answer -notin 'http', 'grpc') { Die "the protocol must be http or grpc, not '$answer'" }
            $values.Proto = $answer
        }
        if ($values.Addr -eq '') {
            if ($values.Proto -eq 'grpc') { $portDefault = '5000' } else { $portDefault = '8080' }
            $answer = (Read-Host "Port to run the broker on [$portDefault]").Trim()
            if ($answer -eq '') { $answer = $portDefault }
            if (-not (Test-Port $answer)) { Die "the port must be a number from 1 to 65535, not '$answer'" }
            if ($values.Proto -eq 'grpc') { $values.Addr = "0.0.0.0:$answer" } else { $values.Addr = "localhost:$answer" }
        }
    }
    # In a console a client asks step by step for its broker, unless -b is given: the protocol, then the port.
    # Redirected input gets no questions.
    if ($command -ne 'broker' -and $values.Broker -eq '' -and (-not [Console]::IsInputRedirected)) {
        if ($values.Proto -eq '') {
            $answer = (Read-Host 'Protocol of the broker: auto, http or grpc [auto]').Trim().ToLower()
            if ($answer -eq '') { $answer = 'auto' }
            if ($answer -notin 'auto', 'http', 'grpc') { Die "the protocol must be auto, http or grpc, not '$answer'" }
            if ($answer -ne 'auto') { $values.Proto = $answer }
        }
        $answer = (Read-Host 'Port of the broker, or Enter to look at 8080 and then 5000').Trim()
        if ($answer -ne '') {
            if (-not (Test-Port $answer)) { Die "the port must be a number from 1 to 65535, not '$answer'" }
            $values.Broker = "localhost:$answer"
        }
    }
    if ($values.Data -eq '') { $values.Data = Join-Path $HOME 'lab4-data' }
    if ($command -eq 'broker') {
        if ($values.Proto -eq '') { $values.Proto = 'http' }
        if ($values.Proto -eq 'grpc') { $addrDefault = '0.0.0.0:5000' } else { $addrDefault = 'localhost:8080' }
        if ($values.Addr -eq '') { $values.Addr = $addrDefault }
        if ($values.Addr -notmatch '^[^:]+:\d+$') {
            Die "the address must be HOST:PORT, for example 0.0.0.0:8080, not '$($values.Addr)'"
        }
    } elseif ($values.Broker -ne '') {
        if ($values.Broker -notmatch '://' -and $values.Proto -ne '') { $values.Broker = "$($values.Proto)://$($values.Broker)" }
    } elseif ($values.Proto -eq 'grpc') {
        $values.Broker = 'grpc://localhost:5000'
    } elseif ($values.Proto -eq 'http') {
        $values.Broker = 'http://localhost:8080'
    } else {
        $values.Broker = @('localhost:8080', 'localhost:5000')
    }
    return $values
}

# True when the program is missing or a source file is newer than it.
function Test-Stale([string]$kind, [string]$proto, [string]$exe, [string]$part) {
    if (-not (Test-Path $exe)) { return $true }
    $built = (Get-Item $exe).LastWriteTime
    if ($kind -eq 'broker') {
        $roots = @(Join-Path $part 'broker')
        if ($proto -eq 'grpc') { $roots += Join-Path $Repo 'Lab4\part2-grpc\proto' }
        $files = @()
        foreach ($root in $roots) {
            if (Test-Path $root) {
                $files += Get-ChildItem -Path $root -Recurse -File |
                    Where-Object { $_.Extension -in '.cs', '.csproj', '.proto' -and $_.FullName -notmatch '\\(bin|obj)\\' }
            }
        }
    } else {
        $files = Get-ChildItem -Path (Join-Path $part 'go') -Recurse -File -Filter *.go
    }
    return [bool]($files | Where-Object { $_.LastWriteTime -gt $built } | Select-Object -First 1)
}

# Builds the program into dist when it is missing or older than its sources.
function Ensure-Program([string]$kind, [string]$proto, [string]$bin, [string]$exe, [string]$part) {
    if (-not (Test-Stale $kind $proto $exe $part)) { return }
    New-Item -ItemType Directory -Force -Path $bin | Out-Null
    if ($kind -eq 'broker') {
        if (-not (Get-Command dotnet -ErrorAction SilentlyContinue)) {
            Die "$(Split-Path $exe -Leaf) is not built, and the .NET SDK is not installed (SDK 10: https://dotnet.microsoft.com/download)."
        }
        Say "Building the $proto broker (C#). The first build takes a minute..."
        & dotnet publish (Join-Path $part 'broker') -c Release -o $bin --nologo -v quiet "-p:AssemblyName=lab4-$proto-broker"
        if ($LASTEXITCODE -ne 0) { Die 'the broker did not build; the messages above say why.' }
    } else {
        if (-not (Get-Command go -ErrorAction SilentlyContinue)) {
            Die "$(Split-Path $exe -Leaf) is not built, and Go is not installed (Go 1.26 or later: https://go.dev/dl)."
        }
        Say "Building the $kind (Go)..."
        $oldCgo = $env:CGO_ENABLED
        $env:CGO_ENABLED = '0'
        Push-Location (Join-Path $part 'go')
        & go build -o $exe "./$kind"
        $code = $LASTEXITCODE
        Pop-Location
        if ($null -eq $oldCgo) { Remove-Item Env:CGO_ENABLED -ErrorAction SilentlyContinue } else { $env:CGO_ENABLED = $oldCgo }
        if ($code -ne 0) { Die "the $kind did not build; the messages above say why." }
    }
}

# The sample files of the lab go into the broker's folder, once.
function Ensure-Files([string]$dir) {
    New-Item -ItemType Directory -Force -Path $dir | Out-Null
    $pairs = @(
        @{ Target = Join-Path $dir 'tokens.txt'; Sample = Join-Path $Repo 'Lab4\tokens.example.txt' },
        @{ Target = Join-Path $dir 'subscribers.txt'; Sample = Join-Path $Repo 'Lab4\subscribers.example.txt' }
    )
    foreach ($pair in $pairs) {
        if (-not (Test-Path $pair.Target) -and (Test-Path $pair.Sample)) { Copy-Item $pair.Sample $pair.Target }
    }
}

# The addresses other devices can use for a broker that listens on every address.
function Show-LanAddresses([string]$proto, [string]$addr) {
    $port = $addr.Split(':')[-1]
    $ips = Get-NetIPAddress -AddressFamily IPv4 -ErrorAction SilentlyContinue |
        Where-Object { $_.IPAddress -notlike '127.*' -and $_.IPAddress -notlike '169.254.*' } |
        ForEach-Object { $_.IPAddress }
    foreach ($ip in $ips) {
        if ($proto -eq 'grpc') { Say "   other devices: -b ${ip}:${port}" } else { Say "   other devices: -b http://${ip}:${port}" }
    }
}

function Quote-Arg([string]$text) {
    if ($text -eq '' -or $text -match '[\s"]') { return '"' + ($text -replace '"', '\"') + '"' }
    return $text
}

# Runs a program in this window (it keeps the keyboard and the screen) and ends with its exit code.
function Invoke-Program([string]$exe, [object[]]$list) {
    $line = ($list | ForEach-Object { Quote-Arg ([string]$_) }) -join ' '
    $process = Start-Process -FilePath $exe -ArgumentList $line -NoNewWindow -Wait -PassThru
    exit $process.ExitCode
}

# With no arguments in a console the runner asks step by step what to run. Redirected input gets the usage.
if ($args.Count -eq 0 -and -not [Console]::IsInputRedirected) {
    $command = Read-Command
    $rest = @()
} else {
    if ($args.Count -eq 0 -or $args[0] -in '-h', '--help', 'help') {
        Show-Usage
        exit 0
    }
    $command = [string]$args[0]
    $rest = @()
    if ($args.Count -gt 1) { $rest = @($args[1..($args.Count - 1)]) }
}
if ($command -notin 'broker', 'subscriber', 'publisher') {
    Show-Usage
    Die "unknown command '$command': use broker, subscriber or publisher"
}

$options = Parse-Options $command $rest
$processor = Get-Processor
$bin = Join-Path $Repo "dist\windows-$processor"

if ($command -eq 'broker') {
    $exe = Join-Path $bin "lab4-$($options.Proto)-broker.exe"
    $part = Join-Path $Repo $(if ($options.Proto -eq 'grpc') { 'Lab4\part2-grpc' } else { 'Lab4\part1-http' })
    Ensure-Program 'broker' $options.Proto $bin $exe $part
    Ensure-Files $options.Data
    Say "Broker ($($options.Proto)) on $($options.Addr), folder $($options.Data). Ctrl+C stops it."
    if ($options.Addr -like '0.0.0.0:*') { Show-LanAddresses $options.Proto $options.Addr }
    $list = @('-addr', $options.Addr, '-data', $options.Data, '-tokens', (Join-Path $options.Data 'tokens.txt'))
    $subscribers = Join-Path $options.Data 'subscribers.txt'
    if (Test-Path $subscribers) { $list += @('-subscribers', $subscribers) }
    Invoke-Program $exe $list
} else {
    # the clients speak both protocols: they are built once, from Lab4\part2-grpc
    $exe = Join-Path $bin "lab4-$command.exe"
    $part = Join-Path $Repo 'Lab4\part2-grpc'
    Ensure-Program $command '' $bin $exe $part
    Invoke-Program $exe @($options.Broker)
}
