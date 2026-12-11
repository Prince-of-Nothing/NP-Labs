# Run and test Lab 4 manually

Lab 4 is **not one program**. Each protocol has three separate console programs:

| Part | Broker | Publisher | Subscriber |
|---|---|---|---|
| HTTP | `lab4-http-broker` | `lab4-http-publisher` | `lab4-http-subscriber` |
| gRPC | `lab4-grpc-broker` | `lab4-grpc-publisher` | `lab4-grpc-subscriber` |

The broker stays running; publishers and subscribers connect to it. The guided
demo starts all three, publishes messages, checks the auth rules, restarts the
broker and checks the persisted ids.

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
~/run-lab4.sh build      # rebuild the six Go binaries
~/run-lab4.sh stop       # stop leftover Lab 4 processes
~/run-lab4.sh status     # show processes and listeners
~/run-lab4.sh tunnel http  # optional Pinggy TCP relay for another device
```

## PC / Windows (PowerShell)

From the repository root:

```powershell
.\run-lab4.ps1              # interactive menu
.\run-lab4.ps1 demo http
.\run-lab4.ps1 demo grpc
.\run-lab4.ps1 demo both
```

<<<<<<< Updated upstream
Individual roles:

```powershell
.\run-lab4.ps1 broker http
.\run-lab4.ps1 subscribe http http://127.0.0.1:8080 grades
.\run-lab4.ps1 publish http http://127.0.0.1:8080 grades Phone tok-phone
```

Use `.\run-lab4.ps1 check`, `build`, `stop`, `status` in the same way.
=======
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
./run-lab4.sh publish http http://127.0.0.1:8080 grades Phone phone_Phn7kR2wZa3B   # terminal 3, one line per message
```

```powershell
.\run-lab4.cmd broker http
.\run-lab4.cmd subscribe http http://127.0.0.1:8080 grades
.\run-lab4.cmd publish http http://127.0.0.1:8080 grades Phone phone_Phn7kR2wZa3B
```

For gRPC use `broker grpc`, `subscribe grpc 127.0.0.1:5000 grades` and
`publish grpc 127.0.0.1:5000 grades Phone phone_Phn7kR2wZa3B`. One subscriber can follow several topics:
`subscribe http http://127.0.0.1:8080 grades,news`.

Other commands, on both systems: `check` (what is installed and missing), `build` (always
rebuild the six programs), `stop` (stop leftover Lab 4 processes), `status` (processes and
listeners). Only the Linux and macOS script also has `tunnel` (an optional TCP relay for another
device, see the README).

## Tokens and accounts: the first run

The brokers read two files, `tokens.txt` (publishers) and `subscribers.txt` (optional
accounts). On the first run the runner copies the examples in `Lab4/`:

- `Lab4/tokens.example.txt`: two sample publishers, the teacher (token `teacher_Tch9xQ2mLpR4`, topics `grades,news`)
  and the phone (token `phone_Phn7kR2wZa3B`, topic `grades`). The lines hold no names;
- `Lab4/subscribers.example.txt`: two sample accounts, one for `grades,news` and one for every topic (`*`).

The files hold **hashes** of the tokens, never the tokens. The tokens above still work, because
the broker checks the hash of what a client sends. The runner never overwrites a file that exists.

Where the files are:

- `broker` and `admin` commands: `~/lab4-manual/<proto>-broker/tokens.txt` (Windows:
  `%USERPROFILE%\lab4-manual\<proto>-broker\tokens.txt`). Set `LAB4_TOKENS` to use another file.
- guided demo: a `tokens.txt` inside the run's folder, written with the demo's own tokens.

The brokers read both files again at **every publish or subscribe**, so you can add, remove
or change a line while the broker runs; no restart is needed. Each broker logs the full path of
the file it uses when it starts, and one line each time the file changes.

## New topic, with its publisher, token and user

Menu option `11` (Linux and macOS: `12`), or the command:

```bash
./run-lab4.sh topic http          # or: topic grpc
```

```powershell
.\run-lab4.cmd topic http
```

It asks for the topic, the publisher with its token, and optionally a user (a subscriber account)
with its token, then prints the two commands to start them. Enter alone makes a token; a token you
type needs at least 8 characters. For a name that already exists the topic is added to it, and you
can ask for a new token if the old one is lost. Answer `y` to "may also create other new topics" to
let the publisher create more topics later, just by publishing to them (`*`).

It writes to the files of the broker folder, so a running broker uses the change at once. The topic
itself appears with its first message. Start the user's subscriber before that first message: a new
account follows a topic from its first start.

## Commands inside a publisher

A line that starts with `/` is a command and is not sent as a message:

| Command | What it does |
|---|---|
| `/login <token>` | use another token, without restarting the publisher |
| `/topic <name>` | publish to another topic |
| `/quit` | leave |

Start a line with `//` to send a message that begins with `/`.

## Admin commands (optional, beyond the assignment)

`admin` edits the files of the broker folder. It is a command on the server, not a network
interface, and the running broker picks up every change at once.

```bash
./run-lab4.sh admin http publishers list                      # the holders with their ids; tokens are shown as "hashed"
./run-lab4.sh admin http publishers add grades,news           # prints the new token and its id ONCE; only its hash is stored
./run-lab4.sh admin http publishers add '*'                   # "*": may create topics (see below)
./run-lab4.sh admin http publishers revoke <id> news          # <id> as "list" shows it
./run-lab4.sh admin http publishers rotate <id>               # a new token; the old one stops working
./run-lab4.sh admin http publishers hash                      # store any plain-text token as a hash
./run-lab4.sh admin http subscribers add grades,news          # prints the account's token and id ONCE
./run-lab4.sh admin http subscribers rewind <id> grades 3     # the next start sends everything after id 3
./run-lab4.sh admin http topics                               # topics, message counts, newest ids, owners
./run-lab4.sh subscribe http http://127.0.0.1:8080 grades,news - <account's token>
```

```powershell
.\run-lab4.cmd admin http publishers list
.\run-lab4.cmd admin http publishers add grades,news
.\run-lab4.cmd subscribe http http://127.0.0.1:8080 grades,news - <account's token>

The lines hold no names. The broker knows each holder by an id (`id-` and 16 hex digits, derived from
its stored secret): `add` prints it and `list` shows it, and the commands that change one holder take
its id. `rotate` and `hash` give a holder a new id and carry its topics, its owned topics and its stored
positions over to the new id. Lines in the older form, with a name in the middle, still work.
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
./run-lab4.sh admin http subscribers add '*'                      # prints the account's token and id once
./run-lab4.sh subscribe http http://127.0.0.1:8080 '*' - <account's token>
```

```powershell
.\run-lab4.cmd admin http subscribers add '*'
.\run-lab4.cmd subscribe http http://127.0.0.1:8080 '*' - <account's token>
```

It checks the topic list every two seconds. When you close it and start it again, it logs in on every
topic and prints what it missed, in order, once. A token the broker does not know ends the program with
`Login refused` and the command that makes the account (exit code 1). `subscribers reset <id> <topic>`
moves one topic's position to the newest message.

## Tests

The automated suite checks the whole behaviour: the admin commands, input rules, two publishers
into one topic, stalled subscribers, accounts with every broker and client pair, topic creation
and ownership, and hashed secrets. It starts its own brokers in a fresh folder for each check and
changes nothing in the repository.

```bash
python3 Lab4/tests/lab4_suite.py          # Windows: python Lab4\tests\lab4_suite.py   (366 checks, about 4 minutes)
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
>>>>>>> Stashed changes

## What the PASS lines mean

| PASS line | Lab task |
|---|---|
| subscriber received 3 messages | Task 1: publish and deliver |
| no token / unknown token / wrong topic / allowed | Task 3: strangers |
| 4 messages persisted before restart; next id 5 | Task 2: restart persistence |

The expected auth results are HTTP `401, 401, 403, 202` and gRPC
`Unauthenticated, Unauthenticated, PermissionDenied, OK`.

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

<<<<<<< Updated upstream
The scripts run the Go binaries (fast, no rebuild). The C# broker/publisher/
subscriber projects are also present and build with .NET SDK 10:
`Lab4/part1-http/*` and `Lab4/part2-grpc/*`. The cross-device evidence includes
C# build and interoperability results; see the evidence README.
=======
The runner uses the Go programs (fast, no rebuild). The C# projects are in `Lab4/part1-http/*` and
`Lab4/part2-grpc/*`, they build with .NET SDK 10, and they have the same behaviour. For the C# brokers
run the admin commands with `dotnet run -- admin ...` in the broker folder. Both brokers and their
clients were tested on Windows in round 6 and on Linux in round 5; see the README "Verified" section.

## When something does not start

- A publish gets `401` (gRPC `Unauthenticated`): the token is not in the file the broker reads. The
  broker prints that file's path when it starts. With the runner it is
  `lab4-manual/<proto>-broker/tokens.txt` in your home folder, **not** `Lab4/tokens.txt`. Add the
  publisher with the "New topic" option, then type `/login <token>` in the publisher.
- A publish gets `403` (gRPC `PermissionDenied`): that publisher may not publish to the topic. Use the
  "New topic" option, or `admin <http|grpc> publishers grant <id> <topic>`.
- `missing command: go` (or `Go is not installed`): install Go 1.26 or later, then run the command again.
- `port ... already in use`: a broker is still running. `./run-lab4.sh stop` (or `.\run-lab4.cmd stop`).
- `binaries not found` after a copy from another computer: run `build`; the programs are built for the
  computer that runs them.
- Windows blocks the script: use `run-lab4.cmd`, which sets the execution policy for that one run.
>>>>>>> Stashed changes
