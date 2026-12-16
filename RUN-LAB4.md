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

## Other computers on the same network (like the Lab 3 chat)

No address is needed when both computers are on the same network (the same Wi-Fi or router):

1. On the broker's computer, start the broker: `run-lab4.cmd broker` (or `./run-lab4.sh broker`). It listens on every
   address, and says that other computers on this network find it by themselves.
2. On the other computer, start a subscriber or a publisher as usual: `run-lab4.cmd subscriber` (or
   `./run-lab4.sh subscriber`). With no broker on that computer, it looks for one on the network and says
   which one it uses, for example `Found the broker at http://192.168.1.41:8080`.
   If no broker answers, it asks for the broker's address: type it (the broker window shows it as
   `other devices: -b ...`), or press Enter to search again.
3. The first time, Windows Firewall may ask about the broker and about the search. Tick **Private networks**
   and click **Allow**. Or run `enable-firewall.ps1` once as Administrator: it opens the lab's ports, the search
   port 5099 (UDP) too.

If the other computer does not find the broker:

- Both computers must be on the same network, and the Wi-Fi must be set to **Private**: Settings, Network &
  internet, Wi-Fi, your network, Network profile type. A VPN can hide the network.
- Give the address yourself. The broker prints it as `other devices: -b http://192.168.1.41:8080`. Then, on the
  other computer: `run-lab4.cmd subscriber -b http://192.168.1.41:8080` (for gRPC: `-b 192.168.1.41:5000`).
- On Windows, an HTTP broker reaches other computers only after `enable-lan-http.ps1` has run once as
  Administrator (it reserves port 8080). The gRPC broker needs no such step: `run-lab4.cmd broker -p grpc`.
- A computer without the runner: give its client the address the broker prints, with `-b`.

An HTTP broker answers only to the name it listens on. With the default `localhost`, use
`-b http://localhost:8080`, not `127.0.0.1`.

## Through SSH, to a broker on another computer

You do not need this on the same network: the section above finds the broker by itself. Use SSH when the other
computer cannot reach the broker directly.

Two scripts connect a computer to a broker that runs on another computer. You start on the broker computer:
`connect.cmd` there collects what the other computer needs and prints one line. Then `connect.sh` on the other
computer uses that line, so you type only the password.

On the broker computer (Windows):

1. Start the broker: `run-lab4.cmd broker`, in its own window. Keep it open. Its default address is enough.
2. In another window, run `connect.cmd`. The first time, right-click it and choose Run as administrator: it installs
   the SSH server if needed, opens port 22 in the firewall and starts the server. Without administrator rights it
   only reports what is missing.
3. It prints one line, for example `ann@192.168.1.20:22`. The line is also saved in `lab4-connect-info.txt` in your
   user folder (`%USERPROFILE%`).

On the other computer (Linux, macOS, or Git Bash on Windows), in the repository folder:

4. Once: `chmod +x connect.sh`. Then `./connect.sh` and paste the line. Or copy `lab4-connect-info.txt` there and run
   `./connect.sh lab4-connect-info.txt`.
5. Type the Windows password of that account when SSH asks. Leave the SSH window open.
6. In another window, `./run-lab4.sh subscriber` (or `publisher`). It finds the broker at `localhost`.
7. Type `exit` in the SSH window to disconnect.

Notes:

- `connect.sh` forwards both ports, 8080 and 5000, so http and grpc both work. It stops with a warning if one of them
  is already used on the other computer, for example by a broker started there. Stop that broker first.
- The first connection saves the broker computer's key on the other computer without asking. If SSH later says that
  the host identification has changed, remove the old key with `ssh-keygen -R 192.168.1.20`, then connect again.
- The address is the one that this PC uses to reach the network by default. `connect.cmd` lists the others too. If the
  other computer cannot connect, check that both are on the same network and that a VPN does not change the address.
- The user name is the Windows account name of the broker computer, and the password is that account's password.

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

- `connect.cmd` and `connect-broker.ps1` (the broker computer) and `connect.sh` (the other computer): the SSH
  connection to a broker on another computer (section above). The same network needs none of them.
- `enable-firewall.ps1`: opens the lab's ports for the broker, including the search port 5099 (UDP).
- `Lab4/part1-http` and `Lab4/part2-grpc`: the brokers (C#) and the clients (Go). The prompt the clients share is
  in `go/internal/lab`.
- The contract of the lab is unchanged. The account calls are added beside it; `Lab4/part2-grpc/proto/broker.proto`
  lists them.
