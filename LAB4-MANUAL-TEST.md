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
PASS HTTP Task 2: 4 messages persisted before restart (4)
PASS HTTP Task 2: 5 messages persisted after restart (5)
PASS HTTP Task 2: next id is 5 (5)
```

The gRPC demo prints the same checks with `Unauthenticated` and
`PermissionDenied`.

PC:

```powershell
cd C:\Users\Unknown\Documents\NP-Labs
.\run-lab4.ps1 demo both
```

If PowerShell blocks it:

```powershell
powershell -ExecutionPolicy Bypass -File .\run-lab4.ps1 demo both
```

## What is where

- Phone runner: `~/run-lab4.sh`
- Phone repo runner: `~/NP-Labs/run-lab4.sh`
- PC runner: `~/NP-Labs/run-lab4.ps1`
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
~/run-lab4.sh publish http http://127.0.0.1:8080 grades Phone phone_Phn7kR2wZa3B
```

gRPC variant:

```bash
~/run-lab4.sh broker grpc
~/run-lab4.sh subscribe grpc 127.0.0.1:5000 grades
~/run-lab4.sh publish grpc 127.0.0.1:5000 grades Phone phone_Phn7kR2wZa3B
```

<<<<<<< Updated upstream
=======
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
~/run-lab4.sh admin http subscribers add grades,news          # prints the account's token and its id (id-...)
~/run-lab4.sh subscribe http http://127.0.0.1:8080 grades,news - <account's token>
~/run-lab4.sh admin http publishers list                      # who may publish where, with their ids
```

Stop bob with Ctrl+C, publish a message, start bob again with the same token: the
broker (not a file on the subscriber's computer) remembers the last acknowledged id
and sends the missed message first. `admin http subscribers reset <id>` forgets it (the id is in `subscribers list`).

Tokens: the broker command keeps its own `tokens.txt` in
`~/lab4-manual/<proto>-broker/` and never overwrites it. Add a line while the
broker runs and the new token works on the next publish.

>>>>>>> Stashed changes
Useful commands:

```bash
~/run-lab4.sh check     # binaries, Go, curl, python, ssh
~/run-lab4.sh build     # rebuild the six Go binaries
~/run-lab4.sh stop      # stop leftover Lab 4 processes
~/run-lab4.sh status    # show processes and listeners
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
   .\run-lab4.ps1 publish http http://<printed-host>:<printed-port> grades PC phone_Phn7kR2wZa3B
   ```

For gRPC use `broker grpc`, `tunnel grpc`, and `host:port` without `http://`.

Direct LAN TCP is blocked in the current phone/PC environment, so the tunnel is
the workaround. If the firewall is opened for TCP 8080/5000, the relay is not
needed. The full cross-device evidence is in
`Lab4/evidence/cross-device-android-2026-12-03/`.

## Notes

- The scripts run the Go binaries. All C# projects are also present and build
  with .NET SDK 10; the report contains the C# build and interoperability
  results.
- Demo logs are written under `~/lab4-manual/` on the phone and
  `%USERPROFILE%\lab4-manual\` on the PC.
- The broker code is the same for the local demo and the two-device run.
