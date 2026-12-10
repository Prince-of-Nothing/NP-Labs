# Run and test Lab 4 on your computer

Lab 4 is **not one program**. Each protocol has three console programs, and the broker
stays running while publishers and subscribers connect to it:

| Part | Broker | Publisher | Subscriber |
|---|---|---|---|
| HTTP | `lab4-http-broker` | `lab4-http-publisher` | `lab4-http-subscriber` |
| gRPC | `lab4-grpc-broker` | `lab4-grpc-publisher` | `lab4-grpc-subscriber` |

The runner starts and stops these programs for you. It is one script for each system:

| System | Command (in the repository root) |
|---|---|
| Linux, macOS, Git Bash on Windows | `./run-lab4.sh` (`chmod +x run-lab4.sh` once, or `bash run-lab4.sh`) |
| Windows | `run-lab4.cmd` (double-click it, or type it in a terminal) |

Both have the same commands. The Windows `run-lab4.cmd` starts `run-lab4.ps1` with the
PowerShell execution policy set for that one run, so nothing has to be changed on the PC.
`run-lab4.exe` is an older launcher for the same script and still works.

## Quick start

You need **Go 1.26 or later** once, to build the six programs (`go version` shows it). The
demo also needs `curl` and `python3` on Linux and macOS (Windows has both the built-in
`curl.exe` and PowerShell). Nothing is installed.

```bash
# Linux or macOS, from the repository root
chmod +x run-lab4.sh
./run-lab4.sh demo          # the complete guided demo, prints PASS/FAIL, both protocols
./run-lab4.sh               # or the menu
```

```powershell
# Windows, from the repository root (or double-click run-lab4.cmd for the menu)
.\run-lab4.cmd demo
.\run-lab4.cmd
```

The first run builds the programs into `dist/<system>-<processor>`, for example
`dist/linux-amd64`, `dist/linux-arm64`, `dist/darwin-arm64` or `dist/windows-amd64`. They are
rebuilt by themselves when a Go source file is newer than a program. The demo and the brokers
use these folders on every system:

- The guided demo uses `127.0.0.1:18080` (HTTP) and `127.0.0.1:15000` (gRPC), so it can run
  while a live broker uses 8080 and 5000.
- It writes its logs and data under a `lab4-manual` folder in your home directory (Windows:
  `%USERPROFILE%\lab4-manual`) and stops every process it started when it finishes.

## Individual roles (three terminals)

```bash
./run-lab4.sh broker http                                    # terminal 1: the broker, foreground
./run-lab4.sh subscribe http http://127.0.0.1:8080 grades    # terminal 2
./run-lab4.sh publish http http://127.0.0.1:8080 grades Phone tok-phone   # terminal 3, one line per message
```

```powershell
.\run-lab4.cmd broker http
.\run-lab4.cmd subscribe http http://127.0.0.1:8080 grades
.\run-lab4.cmd publish http http://127.0.0.1:8080 grades Phone tok-phone
```

For gRPC use `broker grpc`, `subscribe grpc 127.0.0.1:5000 grades` and
`publish grpc 127.0.0.1:5000 grades Phone tok-phone`. One subscriber can follow several topics:
`subscribe http http://127.0.0.1:8080 grades,news`.

Other commands, on both systems: `check` (what is installed and missing), `build` (always
rebuild the six programs), `stop` (stop leftover Lab 4 processes), `status` (processes and
listeners). Only the Linux and macOS script also has `tunnel` (an optional TCP relay for another
device, see the README).

## Tokens and accounts: the first run

The brokers read two files, `tokens.txt` (publishers) and `subscribers.txt` (optional
accounts). On the first run the runner copies the examples in `Lab4/`:

- `Lab4/tokens.example.txt`: the publishers `teacher` (token `tok-teacher`, topics `grades,news`)
  and `phone` (token `tok-phone`, topic `grades`);
- `Lab4/subscribers.example.txt`: the accounts `alice` and `bob`.

The files hold **hashes** of the tokens, never the tokens. The tokens above still work, because
the broker checks the hash of what a client sends. The runner never overwrites a file that exists.

Where the files are:

- `broker` and `admin` commands: `~/lab4-manual/<proto>-broker/tokens.txt` (Windows:
  `%USERPROFILE%\lab4-manual\<proto>-broker\tokens.txt`). Set `LAB4_TOKENS` to use another file.
- guided demo: a `tokens.txt` inside the run's folder, written with the demo's own tokens.

The brokers read both files again at **every publish or subscribe**, so you can add, remove
or change a line while the broker runs; no restart is needed. Each broker logs the full path of
the file it uses when it starts, and one line each time the file changes.

## Admin commands (optional, beyond the assignment)

`admin` edits the files of the broker folder. It is a command on the server, not a network
interface, and the running broker picks up every change at once.

```bash
./run-lab4.sh admin http publishers list                      # tokens are shown as "hashed"
./run-lab4.sh admin http publishers add ana grades,news       # prints a new token ONCE; only its hash is stored
./run-lab4.sh admin http publishers add ana2 '*'              # "*": may create topics (see below)
./run-lab4.sh admin http publishers revoke ana news
./run-lab4.sh admin http publishers rotate ana                # a new token; the old one stops working
./run-lab4.sh admin http publishers hash                      # store any plain-text token as a hash
./run-lab4.sh admin http subscribers add bob grades,news      # prints bob's account token once
./run-lab4.sh admin http subscribers rewind bob grades 3      # the next start sends everything after id 3
./run-lab4.sh admin http topics                               # topics, message counts, newest ids, owners
./run-lab4.sh subscribe http http://127.0.0.1:8080 grades,news bob <bob's token>
```

```powershell
.\run-lab4.cmd admin http publishers list
.\run-lab4.cmd admin http publishers add ana grades,news
.\run-lab4.cmd subscribe http http://127.0.0.1:8080 grades,news bob <bob's token>
```

Use `admin grpc ...` for the gRPC broker folder. `*` in a publisher's list lets that publisher
create a topic that does not exist yet; the publisher then owns the topic (its owner is kept on
disk, so it survives a restart). A publisher without `*` can only use the topics on its line,
and for a topic that exists, the topic must be on its line or belong to it. Details are in the
README under "Topic creation and ownership".

## Catching up after being away (optional, beyond the assignment)

A subscriber given a **name** receives the messages it missed while it was away:

```bash
./run-lab4.sh subscribe http http://127.0.0.1:8080 grades,news phone
```

It keeps the id of the last message it printed for each topic in `subscriber-<name>.state` in
the current folder, and on the next start asks the broker for the missed ones first. A
subscriber without a name receives only the messages published after it subscribed, as the
assignment says. An account (see above) keeps its position on the broker instead, so it can
continue from another computer.

## Subscribers that follow every topic (`*`)

An account whose line says `*` follows every topic, including the topics created later. Give the topic
as `*`:

```bash
./run-lab4.sh admin http subscribers add bob '*'                  # prints bob's token once
./run-lab4.sh subscribe http http://127.0.0.1:8080 '*' - <bob's token>
```

```powershell
.un-lab4.cmd admin http subscribers add bob '*'
.un-lab4.cmd subscribe http http://127.0.0.1:8080 '*' - <bob's token>
```

It checks the topic list every two seconds. When you close it and start it again, it logs in on every
topic and prints what it missed, in order, once. A token the broker does not know ends the program with
`Login refused` and the command that makes the account (exit code 1). `subscribers reset <name> <topic>`
moves one topic's position to the newest message.

## Tests

The automated suite checks the whole behaviour: the admin commands, input rules, two publishers
into one topic, stalled subscribers, accounts with every broker and client pair, topic creation
and ownership, and hashed secrets. It starts its own brokers in a fresh folder for each check and
changes nothing in the repository.

```bash
python3 Lab4/tests/lab4_suite.py          # Windows: python Lab4\tests\lab4_suite.py   (354 checks, about 4 minutes)
```

It needs the six Go programs in `dist/<system>-<processor>` (`./run-lab4.sh build`) and the C# projects
built once (`dotnet build` in `Lab4/part1-http/broker`, `Lab4/part2-grpc/broker`, and the two clients of each
part). Name one phase to run only that part: `python3 Lab4/tests/lab4_suite.py create hashing`. The whole run
takes a few minutes; the two 408 checks and the stalled-subscriber checks wait 30 seconds each.

The suite's phases: `admin`, `robust` (HTTP input rules, 408 and Ctrl+C), `multi` (two publishers into one
topic), `slow` (a stalled subscriber), `accounts` (accounts with every broker and client pair), `create` (topic
creation and ownership), `hashing` (hashed secrets written by the other language's admin, plain-text migration) and
`wildcard` (subscribers that follow `*`: login, a topic created later, a close, replay on every topic, the files,
refused tokens). Name phases to run only those.

A live walkthrough of the four brokers prints every line it shows and records it for a video:
`python Lab4/tests/live/live.py` (Windows; see the header of the file), then
`python Lab4/tests/live/render_video.py` renders the transcript as an animated WebP. The coverage tests of the C#
brokers are in `Lab4/tests/coverage-cs/` (`dotnet test` in each folder, with `--collect:"XPlat Code Coverage"`); the
numbers of round 7 are in `Lab4/evidence/round-7-live-test/coverage-summary.md`.

## What the PASS lines mean

| PASS line | What it checks |
|---|---|
| subscriber received messages, in order | Task 1: publish and deliver |
| no token / unknown token / wrong topic / allowed | Task 3: strangers |
| tokens.txt: token added ... works at once / removed ... refused | `tokens.txt` is read at every publish |
| several topics | one subscriber follows two topics |
| accounts | an account gets what it missed, an acknowledged message is not sent again, an unknown account token is refused |
| resume | a named subscriber gets what it missed, also across a broker restart; an unnamed one does not |
| 4 messages saved on disk before the crash; 5 after the restart; next id is 5 | Task 2: restart persistence (after a forced stop) |

The expected auth results are HTTP `401, 401, 403, 202` and gRPC
`Unauthenticated, Unauthenticated, PermissionDenied, OK`.

## C# implementations

The runner uses the Go programs (fast, no rebuild). The C# projects are in `Lab4/part1-http/*` and
`Lab4/part2-grpc/*`, they build with .NET SDK 10, and they have the same behaviour. For the C# brokers
run the admin commands with `dotnet run -- admin ...` in the broker folder. Both brokers and their
clients were tested on Windows in round 6 and on Linux in round 5; see the README "Verified" section.

## When something does not start

- `missing command: go` (or `Go is not installed`): install Go 1.26 or later, then run the command again.
- `port ... already in use`: a broker is still running. `./run-lab4.sh stop` (or `.\run-lab4.cmd stop`).
- `binaries not found` after a copy from another computer: run `build`; the programs are built for the
  computer that runs them.
- Windows blocks the script: use `run-lab4.cmd`, which sets the execution policy for that one run.
