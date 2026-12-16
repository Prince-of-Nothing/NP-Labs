# Run Lab 4 on your computer

Lab 4 has three programs: a **broker** (the server), a **subscriber** and a **publisher**. The runner starts
each one with a single command, in its own window.

## Quick start

Linux, macOS or Git Bash on Windows, from the repository root (once: `chmod +x run-lab4.sh`):

```
./run-lab4.sh broker        # window 1: the broker, until Ctrl+C
./run-lab4.sh subscriber    # window 2: a prompt for a subscriber
./run-lab4.sh publisher     # window 3: a prompt for a publisher
```

With no command, `./run-lab4.sh` asks step by step what to start (the same menu as the Windows runner), and asks again
when a program ends (`q` quits). Ctrl+C stops the program that is running and brings the menu back.

Windows, from the repository root. With no command (or by double-clicking `run-lab4.cmd`), the runner asks step by
step what to start, and asks again when a program ends (`q` quits):

```
.\run-lab4.cmd broker
.\run-lab4.cmd subscriber
.\run-lab4.cmd publisher
```

`run-lab4.exe` and `run-lab4.cmd` start the script with `-ExecutionPolicy Bypass`, so they run even where Windows
blocks scripts. If you start `run-lab4.ps1` on its own and PowerShell says "running scripts is disabled on this
system", use `powershell -ExecutionPolicy Bypass -File .\run-lab4.ps1`, or the exe or the cmd. That allows the one
run only: the policy of the PC does not change.

The broker asks two questions when it starts: the protocol (`http` or `grpc`, Enter for `http`) and the port (Enter
for 8080, or 5000 for gRPC). `-p` and `-a` answer them without the questions. The subscriber and the publisher ask
nothing: when they start they look for a broker that is running, HTTP or gRPC. If they find none, set the port at
their prompt with `/port 8080` (or `/port 5000` for gRPC) before you log in. `./run-lab4.sh <command> --help` lists
the options.

The first run of a command builds what it needs into `dist/`: the clients need Go 1.26 or later, and the broker
needs the .NET SDK 10. A changed source file is built again by the next run.

## Log in and try it

If a program found no broker when it started, set the broker's port first, with `/port 8080` (or `/port 5000` for
gRPC). Then log in as below.

Publisher window:

```
/register "ana" "anapass"            make an account, then log in
/create_topic "grades" "topicpw"     make a topic; ana may publish to it
/publish "grades" "Lab 4 works"      publish one message
/publish_focus "grades"              every line typed is a message until /exit
```

Subscriber window:

```
/register "bob" "bobpass"           make an account, then log in
/subscribe "grades"                 print the messages of grades from now on
```

Before login only `/register`, `/login`, `/help` and `/exit` work. Put words with spaces in quotes.

## Commands

Publisher, after login:

| Command | What it does |
|---|---|
| `/create_topic "topic" "password"` | makes a topic (topics cannot be deleted); its creator may publish to it |
| `/authentificate_topic "topic" "password"` | lets this account publish to a topic it did not create |
| `/publish "topic" "message"` | publishes one message |
| `/publish_focus "topic"` | every line typed is published to the topic until `/exit` |

Subscriber, after login:

| Command | What it does |
|---|---|
| `/subscribe "topic"` | prints the messages of a topic, from the newest one on |
| `/unsubscribe "topic"` | stops printing a topic |

Both: `/help` lists the commands. `/exit` leaves focus mode, or ends the prompt.

## Accounts, topics and missed messages

- A name is 1 to 32 letters, digits, `_` or `-`, and is unique across both roles. A password is 1 to 200
  characters. The broker keeps a hash of each password, never the password.
- Accounts, topics, subscriptions and messages are saved by the broker and survive a restart.
- A subscriber that logs in gets the messages it missed: those after the last one it printed on each topic.
  A new subscription starts at the newest message, so it gets only what is published after it.
- After a broker restart, a prompt logs in again by itself, with the name and password typed in that window.

## The broker's folder

The default is `~/lab4-data` (on Windows `%USERPROFILE%\lab4-data`). Change it with `-d FOLDER`. The first run
copies the sample `tokens.txt` and `subscribers.txt` of the lab into it. The accounts, the topics, the
subscriptions and the messages are kept in `lab4.db` in that folder.

An HTTP broker and a gRPC broker on the same folder share all of it: an account made through one works on the
other, and a message published through one reaches the subscribers of the other. Delete the folder to start
again. A folder from an earlier version (`~/lab4-data/http` or `~/lab4-data/grpc`) is not read by default; give
its path with `-d`, and its accounts and messages are imported into `lab4.db` the first time.

## Other devices (a phone, another computer)

1. Start the broker on every address: `./run-lab4.sh broker -a 0.0.0.0:8080` (for gRPC the default,
   `0.0.0.0:5000`, already is). The runner prints the addresses to use.
2. On the other device, start a client with `-b`: `./run-lab4.sh publisher -b <address>:8080` (for gRPC,
   `-b <address>:5000`). The client says which broker it found.
3. On Windows, run `enable-lan-http.ps1` once as Administrator, so an HTTP broker can listen on every address,
   and `enable-firewall.ps1` as Administrator to allow the lab's ports.

An HTTP broker answers only to the name it listens on. With the default `localhost`, use
`-b http://localhost:8080`, not `127.0.0.1`.

## Through SSH, to a broker on another computer

If the broker runs on another computer that accepts SSH, `connect.cmd` (Windows) or `./connect.sh` (Linux, macOS,
Git Bash) opens an SSH session that forwards the broker's port to this computer. The subscriber and the publisher
then find the broker at `localhost`, as if it ran here, so no broker address is needed. Once, on Linux or macOS:
`chmod +x connect.sh`.

1. On the broker computer an SSH server must run. On Windows, install the OpenSSH Server feature as Administrator
   (`Add-WindowsCapability -Online -Name OpenSSH.Server~~~~0.0.1.0`), then `Start-Service sshd`. On Debian or Ubuntu,
   `sudo apt install openssh-server`. On macOS, turn on Remote Login in System Settings, General, Sharing. The broker
   must run there too: `run-lab4.cmd broker` or `./run-lab4.sh broker`. Its default address is enough, because the
   SSH session reaches it from the broker computer itself.
2. On this computer, run `connect.cmd` or `./connect.sh`. It asks for the broker computer's address, your SSH user
   name there (Enter for the name used on this computer), the SSH port (Enter for 22), and the broker to reach: 1 for
   http (port 8080), 2 for grpc (port 5000), 3 for both (Enter).
3. Leave the SSH window open. In another window on this computer, start a client as above. If it says that no broker
   answers, type `/port 8080` (or `/port 5000` for grpc) at its prompt.
4. Type `exit` in the SSH window to close the connection. The forwarding ends with it.

The first time, SSH asks you to confirm the broker computer's key (type `yes`), then asks for the password, unless
you use a key. The script checks that the ssh client is installed (it says how to install it if not) and that the
ports are free on this computer: a broker started here on 8080 or 5000 must be stopped first. It changes no
settings on either computer.

## When something does not start

- `already in use`: another broker has the port. Stop it (Ctrl+C in its window), or use `-a` with another port.
- `cannot be reached`: the broker is not running, or `-b` has the wrong address.
- `no broker answers at ...`: no broker is running at the addresses the client tried (the defaults are
  `localhost:8080` and `localhost:5000`). Start one, then set its port with `/port N` at the prompt, or give its
  address with `-b`.
- `refused: ... is a publisher account` (or subscriber): the prompt's role is different. Log in with an account of its role.
- `refused: authenticate the topic first`: give the topic's password with `/authentificate_topic`.
- A build error names the tool that is missing (Go 1.26, or the .NET SDK 10).
- Windows blocks the script: use `run-lab4.cmd`, which allows it for that one run.

## Files

- `connect.cmd` and `connect.sh`: the SSH connection to a broker on another computer (section above).
- `Lab4/part1-http` and `Lab4/part2-grpc`: the brokers (C#) and the clients (Go). The prompt the clients share is
  in `go/internal/lab`.
- The contract of the lab is unchanged. The account calls are added beside it; `Lab4/part2-grpc/proto/broker.proto`
  lists them.
