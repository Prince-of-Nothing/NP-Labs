# Run and test Lab 4 manually

Lab 4 is **not one program**. Each protocol has three separate console programs:

| Part | Broker | Publisher | Subscriber |
|---|---|---|---|
| HTTP | `lab4-http-broker` | `lab4-http-publisher` | `lab4-http-subscriber` |
| gRPC | `lab4-grpc-broker` | `lab4-grpc-publisher` | `lab4-grpc-subscriber` |

The broker stays running; publishers and subscribers connect to it. The guided
demo starts all three, publishes messages, checks the auth rules, edits
`tokens.txt` while the broker runs, follows two topics with one subscriber,
creates a subscriber account with the admin command and lets it catch up,
catches up a named subscriber, crashes the broker with `kill -9`, restarts it and
checks the saved ids.

## Phone / Android (Bash)

The script is in the home directory and in the repository root:

```bash
~/run-lab4.sh              # interactive menu
~/run-lab4.sh demo http    # complete HTTP test, prints PASS/FAIL
~/run-lab4.sh demo grpc    # complete gRPC test
~/run-lab4.sh demo both    # both
```

The guided demo uses `127.0.0.1:18080` for HTTP and `127.0.0.1:15000` for gRPC, so it can run while a live broker uses 8080/5000. It writes logs under `~/lab4-manual/` and stops the processes when it finishes.

Individual roles (open three terminals):

```bash
# terminal 1
~/run-lab4.sh broker http

# terminal 2
~/run-lab4.sh subscribe http http://127.0.0.1:8080 grades

# terminal 3 (type one line per message)
~/run-lab4.sh publish http http://127.0.0.1:8080 grades Phone tok-phone
```

For gRPC use `broker grpc`, `subscribe grpc 127.0.0.1:5000 grades`, and
`publish grpc 127.0.0.1:5000 grades Phone tok-phone`.

Useful commands:

```bash
~/run-lab4.sh check      # binaries, Go, curl, python, ssh
~/run-lab4.sh build      # always rebuild the six Go binaries
~/run-lab4.sh stop       # stop leftover Lab 4 processes
~/run-lab4.sh status     # show processes and listeners
~/run-lab4.sh tunnel http  # optional Pinggy TCP relay for another device
```

The scripts also rebuild the binaries by themselves when a Go source file is
newer than a binary (only if Go is installed), so an old binary cannot be run
by mistake.

## PC / Windows (PowerShell)

From the repository root:

```powershell
.\run-lab4.ps1              # interactive menu
.\run-lab4.ps1 demo http
.\run-lab4.ps1 demo grpc
.\run-lab4.ps1 demo both
```

Individual roles:

```powershell
.\run-lab4.ps1 broker http
.\run-lab4.ps1 subscribe http http://127.0.0.1:8080 grades
.\run-lab4.ps1 publish http http://127.0.0.1:8080 grades Phone tok-phone
```

Use `.\run-lab4.ps1 check`, `build`, `stop`, `status` in the same way.

`run-lab4.exe` is a small launcher: it starts `run-lab4.ps1` from the folder it
is in, with the same arguments, so the exe and the script cannot differ. Keep
the two files together in the repository root. Its source is in
`Lab4/tools/run-lab4-launcher/` (build it with `GOOS=windows go build`).

## tokens.txt

The runner creates `tokens.txt` only when it is missing and never overwrites it:

- `broker` command: `~/lab4-manual/<proto>-broker/tokens.txt` (PC: `$HOME\lab4-manual\<proto>-broker\tokens.txt`).
  Set `LAB4_TOKENS` to use another file.
- guided demo: `tokens.txt` inside the run's folder.

The brokers read the file again at **every publish**, so you can add or remove a
line while the broker runs; no restart is needed. The broker log prints the full
path of the file it uses when it starts, and one line each time the file
changes. Every broker folder has its own copy: editing another copy changes
nothing.

## Several topics, and catching up after being away

One subscriber can follow several topics: put them in one comma-separated
argument.

```bash
~/run-lab4.sh subscribe http http://127.0.0.1:8080 grades,news
```

```powershell
.\run-lab4.ps1 subscribe http http://127.0.0.1:8080 grades,news
```

Each line is printed as `[topic] sender: body`.

A subscriber that is given a **name** also receives the messages published
while it was not connected:

```bash
~/run-lab4.sh subscribe http http://127.0.0.1:8080 grades,news phone
```

The subscriber keeps the id of the last message it printed for each topic in
`subscriber-<name>.state` in the current folder. When it starts again with the
same name it sends those ids to the broker, which sends the missed messages
first and the live ones after them. The first start of a name receives new
messages only, and a subscriber without a name behaves exactly as the
assignment says: it receives only the messages published after it subscribed.
The catch-up is an addition beyond the assignment.

## Subscriber accounts and the admin commands (optional, beyond the assignment)

A subscriber that is only a session has no state file, so the **broker** can keep its
position: an account is a line `<token> <account> <topics>` in `subscribers.txt`, and the
subscriber sends the account token and acknowledges each message it printed. The
`admin` command edits `tokens.txt` and `subscribers.txt` of the broker folder (it is
not a network interface, and a running broker picks the change up at once):

```bash
~/run-lab4.sh admin http publishers list                      # tokens are shown as 8 characters + ...
~/run-lab4.sh admin http publishers add alice grades,news     # prints a new random token
~/run-lab4.sh admin http publishers revoke alice news
~/run-lab4.sh admin http publishers rotate alice
~/run-lab4.sh admin http subscribers add bob grades,news      # prints bob's account token
~/run-lab4.sh admin http subscribers list                     # accounts, topics, stored positions
~/run-lab4.sh admin http subscribers rewind bob grades 3      # next start sends everything after id 3
~/run-lab4.sh admin http subscribers reset bob                # forget bob's positions
~/run-lab4.sh admin http topics                               # stored topics, sizes, newest ids
~/run-lab4.sh subscribe http http://127.0.0.1:8080 grades,news bob <bob's token>
```

```powershell
.\run-lab4.ps1 admin http publishers list
.\run-lab4.ps1 admin http subscribers add bob grades,news
.\run-lab4.ps1 subscribe http http://127.0.0.1:8080 grades,news bob <bob's token>
```

`admin grpc ...` is the same for the gRPC broker folder. The files live in
`~/lab4-manual/<proto>-broker/` (`tokens.txt`, `subscribers.txt`, `data/.positions/`).
To try it by hand: add an account, start the subscriber with its token, stop it with
Ctrl+C, publish a message, start it again with the same token: the missed message
arrives first, and the line `Account "bob" on topic=grades: resuming after id N, M
missed message(s) first` says so. Delivery is at least once (a crash between printing
and acknowledging repeats one message). A subscriber without a token still gets only
what is published after it subscribes.

## What the PASS lines mean

| PASS line | What it checks |
|---|---|
| subscriber received 3 messages | Task 1: publish and deliver |
| no token / unknown token / wrong topic / allowed | Task 3: strangers |
| tokens.txt: token added ... works at once / removed ... refused | `tokens.txt` is read at every publish |
| several topics | one subscriber follows two topics |
| accounts | the admin command creates a subscriber account; the account gets what it missed, an acknowledged message is not sent again, an unknown account token is refused |
| resume | a named subscriber gets what it missed, also across a broker restart; an unnamed one does not |
| 4 messages saved on disk before the crash; 5 after the restart; next id is 5 | Task 2: restart persistence (after `kill -9`) |

The expected auth results are HTTP `401, 401, 403, 202` and gRPC
`Unauthenticated, Unauthenticated, PermissionDenied, OK`.

The persistence lines count the messages on disk in `data/<topic>/`. The broker
writes every message to `messages.journal` before it answers, and folds the
journal into `messages.json` every 100 messages, so the runner reads both files.

## Cross-device testing

The full cross-device evidence is in
`Lab4/evidence/cross-device-android-2026-12-03/`. The phone and this PC are on
the same Wi-Fi, but both hosts refuse inbound TCP in the test environment
(Android app sandbox and Windows firewall without an elevated rule). A direct
LAN test therefore needs one of:

- an open firewall for TCP 8080/5000 on the host that runs the broker, or
- an outbound TCP relay such as `~/run-lab4.sh tunnel http` on the phone and
  the printed `host:port` as the client address on the PC.

The guided local demo does not need a network relay. The broker code is the same
in both cases.

## C# implementations

The scripts run the Go binaries (fast, no rebuild). The C# broker/publisher/
subscriber projects are also present and build with .NET SDK 10:
`Lab4/part1-http/*` and `Lab4/part2-grpc/*`. They have the same behaviour
(tokens reload, several topics, catch-up, accounts and the `admin` command: for the
C# brokers run `dotnet run -- admin ...` in the broker folder). The C# projects were
built and tested on Linux only, not on Windows. The cross-device evidence includes C#
build and interoperability results; see the evidence README.
