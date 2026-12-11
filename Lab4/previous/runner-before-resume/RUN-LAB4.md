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

Individual roles:

```powershell
.\run-lab4.ps1 broker http
.\run-lab4.ps1 subscribe http http://127.0.0.1:8080 grades
.\run-lab4.ps1 publish http http://127.0.0.1:8080 grades Phone tok-phone
```

Use `.\run-lab4.ps1 check`, `build`, `stop`, `status` in the same way.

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

The scripts run the Go binaries (fast, no rebuild). The C# broker/publisher/
subscriber projects are also present and build with .NET SDK 10:
`Lab4/part1-http/*` and `Lab4/part2-grpc/*`. The cross-device evidence includes
C# build and interoperability results; see the evidence README.
