# Lab 4 — manual test cheat sheet

Lab 4 is **not one program**. Each protocol has three separate console programs:

| Part | Broker | Publisher | Subscriber |
|---|---|---|---|
| HTTP | `lab4-http-broker` | `lab4-http-publisher` | `lab4-http-subscriber` |
| gRPC | `lab4-grpc-broker` | `lab4-grpc-publisher` | `lab4-grpc-subscriber` |

The broker must stay running while publishers and subscribers connect. The
guided runner starts all three, runs the checks and prints `PASS`/`FAIL`.

## Quickest test

Phone:

```bash
~/run-lab4.sh
```

Choose `3` for both demos, or run them directly:

```bash
~/run-lab4.sh demo http
~/run-lab4.sh demo grpc
~/run-lab4.sh demo both
```

The demo uses ports `18080` (HTTP) and `15000` (gRPC), so it can run while the live demo uses `8080`/`5000`.

Expected output includes:

```text
PASS HTTP Task 1: subscriber received 3 messages (3)
PASS HTTP Task 3: no token (401)
PASS HTTP Task 3: unknown token (401)
PASS HTTP Task 3: wrong topic (403)
PASS HTTP Task 3: allowed token (202)
PASS HTTP tokens.txt: token not in the file is refused
PASS HTTP tokens.txt: token added to the file works at once, no restart
PASS HTTP tokens.txt: token removed from the file is refused at once
PASS HTTP several topics: one subscriber got the news message
PASS HTTP several topics: the same subscriber got the sports message
PASS HTTP accounts: the admin command created the account
PASS HTTP accounts: missed message 1 delivered to the account
PASS HTTP accounts: missed message 2 delivered to the account
PASS HTTP accounts: acknowledged messages are not sent again
PASS HTTP accounts: an unknown account token is refused
PASS HTTP resume: missed message 1 delivered after the subscriber came back
PASS HTTP resume: missed message 2 delivered after the subscriber came back
PASS HTTP resume: an unnamed subscriber gets no old messages (0)
PASS HTTP Task 2: 4 messages saved on disk before the crash (4)
PASS HTTP Task 2: 5 messages saved after the restart (5)
PASS HTTP Task 2: next id is 5 (5)
PASS HTTP resume: a message published before the crash reaches the subscriber after the restart
```

The gRPC demo prints the same checks with `Unauthenticated` and
`PermissionDenied` (22 PASS lines per protocol, 44 for `demo both`). The broker is ended with `kill -9` (Windows:
`Stop-Process -Force`) between the two persistence lines, so nothing is saved on
exit: every message is already in `messages.journal` when the publish is answered.

PC:

```powershell
cd C:\Users\Unknown\Documents\NP-Labs
.\run-lab4.ps1 demo both
```

If PowerShell blocks it:

```powershell
powershell -ExecutionPolicy Bypass -File .\run-lab4.ps1 demo both
```

`run-lab4.exe` starts the same script (keep both files in the same folder).

## What is where

- Phone runner: `~/run-lab4.sh`
- Phone repo runner: `~/NP-Labs/run-lab4.sh`
- PC runner: `~/NP-Labs/run-lab4.ps1` (and the launcher `run-lab4.exe`)
- Full guide: `~/RUN-LAB4.md`
- Repo guide: `~/NP-Labs/RUN-LAB4.md`

## Run the roles manually

Open three terminals on the phone:

```bash
# Terminal 1 — broker
~/run-lab4.sh broker http

# Terminal 2 — subscriber
~/run-lab4.sh subscribe http http://127.0.0.1:8080 grades

# Terminal 3 — publisher; type one line per message
~/run-lab4.sh publish http http://127.0.0.1:8080 grades Phone tok-phone
```

gRPC variant:

```bash
~/run-lab4.sh broker grpc
~/run-lab4.sh subscribe grpc 127.0.0.1:5000 grades
~/run-lab4.sh publish grpc 127.0.0.1:5000 grades Phone tok-phone
```

One subscriber on several topics, and a named subscriber that catches up:

```bash
~/run-lab4.sh subscribe http http://127.0.0.1:8080 grades,news          # two topics
~/run-lab4.sh subscribe http http://127.0.0.1:8080 grades,news phone    # named: also gets what it missed
```

To try the catch-up by hand: start the named subscriber, stop it with Ctrl+C,
publish a message, start it again with the same name. The missed message arrives
first. A subscriber without a name gets only the messages published after it
subscribed (the assignment's rule); the catch-up for named subscribers is an
addition.

Subscriber accounts and the admin commands (optional, beyond the assignment; see `RUN-LAB4.md`):

```bash
~/run-lab4.sh admin http subscribers add bob grades,news     # prints bob's account token
~/run-lab4.sh subscribe http http://127.0.0.1:8080 grades,news bob <bob's token>
~/run-lab4.sh admin http publishers list                      # who may publish where
```

Stop bob with Ctrl+C, publish a message, start bob again with the same token: the
broker (not a file on the subscriber's computer) remembers the last acknowledged id
and sends the missed message first. `admin http subscribers reset bob` forgets it.

Tokens: the broker command keeps its own `tokens.txt` in
`~/lab4-manual/<proto>-broker/` and never overwrites it. Add a line while the
broker runs and the new token works on the next publish.

Useful commands:

```bash
~/run-lab4.sh check     # binaries, Go, curl, python, ssh
~/run-lab4.sh build     # always rebuild the six Go binaries
~/run-lab4.sh stop      # stop leftover Lab 4 processes
~/run-lab4.sh status    # show processes and listeners
~/run-lab4.sh admin http topics   # stored topics of the HTTP broker folder
```

## Two devices

The guided demo is local, which is the reliable way to check the three tasks.
For a real two-device run:

1. On the phone, start the broker and a tunnel:

   ```bash
   ~/run-lab4.sh broker http
   ~/run-lab4.sh tunnel http
   ```

2. Use the printed `tcp://...` address on the PC:

   ```powershell
   .\run-lab4.ps1 subscribe http http://<printed-host>:<printed-port> grades
   .\run-lab4.ps1 publish http http://<printed-host>:<printed-port> grades PC tok-phone
   ```

For gRPC use `broker grpc`, `tunnel grpc`, and `host:port` without `http://`.

Direct LAN TCP is blocked in the current phone/PC environment, so the tunnel is
the workaround. If the firewall is opened for TCP 8080/5000, the relay is not
needed. The full cross-device evidence is in
`Lab4/evidence/cross-device-android-2026-12-03/`.

## Notes

- The scripts run the Go binaries. All C# projects are also present and build
  with .NET SDK 10; the report contains the C# build and interoperability
  results. The C# projects were built and tested on Linux only, not on Windows.
- The scripts rebuild a binary when a Go source file is newer than it (if Go is
  installed). `build` always rebuilds.
- Demo logs are written under `~/lab4-manual/` on the phone and
  `%USERPROFILE%\lab4-manual\` on the PC.
- The broker code is the same for the local demo and the two-device run.
