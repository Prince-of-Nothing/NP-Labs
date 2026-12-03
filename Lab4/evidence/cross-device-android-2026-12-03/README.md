# Lab 4 — Android ↔ Windows cross-device validation (2026-12-03)

This run checks the **tested `main` code** (`bbde83e`, 2026-11-27; later
commits are documentation and evidence only) after the concurrency,
persistence and authentication fixes. It repeats the three lab
tasks across two devices and adds cross-language checks with the C#
implementations.

The earlier evidence folders (`cross-device-2026-11-26` and
`two-desktop-2026-11-26`) describe the pre-fix code. This folder is the
post-fix, cross-device run referenced by the report.

## Machines and network

| Role | Device | Runtime | Address |
|---|---|---|---|
| Phone | Android, Debian 13 proot (FluxLinux), aarch64 | Go 1.27.4 linux/arm64 | `192.168.1.5` (Wi-Fi) |
| PC | Windows 10.0.19044, x64 | Go 1.27.0 windows/amd64; .NET SDK 10.0.403 | `192.168.1.26` (Wi-Fi, same `/24`) |

`ping` works between the two hosts, but inbound TCP to both hosts is blocked:
the Android app sandbox does not accept inbound connections, and the Windows
firewall has no allow rule (the shell is not elevated). To still exercise real
TCP between the devices, each broker was exposed through a free **Pinggy TCP
relay** initiated as an outbound SSH remote-forward:

```
ssh -T -p 443 -R0:localhost:8080 tcp@a.pinggy.io
```

The relay is a test-harness workaround, not part of the broker. It carries the
same HTTP/1.1 and HTTP/2 (gRPC) traffic; no application code was changed for it.
For a real LAN deployment, open TCP 8080/5000 in the host firewall instead.

Successful relay endpoints used in this run (60-minute free tunnels):

| Broker | Relay endpoint |
|---|---|
| Phone HTTP, port 8080 | `spemy-89-238-156-198.run.pinggy-free.link:45569` |
| Phone HTTP, port 8080 (C# clients) | `ngfmy-2a0d-5600-19-22--14.run.pinggy-free.link:44257` |
| Phone gRPC, port 5000 | `tuaog-89-238-156-198.run.pinggy-free.link:45627` |
| PC HTTP, port 8080 | `lpbbe-92-115-24-1.run.pinggy-free.link:45669` |
| PC gRPC, port 5000 | `ygbyo-92-115-24-1.run.pinggy-free.link:39357` |

The tunnel transcripts are in [`tunnels/`](./tunnels/). The endpoints have
expired; the logs are retained as evidence of the path.

## Test matrix

Rows 1–4 have full raw logs, publisher and subscriber output, broker logs and
the persisted `messages.json`. Rows 5–11 are supplementary C#/resilience checks;
the logs or data for each are named in its section.

| # | Contract | Broker | Clients | Task 1 | Task 2 | Task 3 |
|---|---|---|---|---|---|---|
| 1 | HTTP | Phone | 2 PC publishers + 2 PC subscribers | ids 1–10 unique; both subscribers 10/10 in order | 11 persisted; restart → id 12; 12 persisted | 401 / 401 / 403 / 202 |
| 2 | HTTP | PC | 2 phone publishers + 2 phone subscribers | ids 1–10 unique; both subscribers 10/10 in order | 11 persisted; restart → id 12; 12 persisted | 401 / 401 / 403 / 202 |
| 3 | gRPC | Phone | 2 PC publishers + 2 PC subscribers | ids 1–10 unique; both subscribers 10/10 in order | 11 persisted; restart → id 12; 12 persisted | Unauthenticated / Unauthenticated / PermissionDenied / OK |
| 4 | gRPC | PC | 2 phone publishers + 2 phone subscribers | ids 1–10 unique; both subscribers 10/10 in order | 11 persisted; restart → id 12; 12 persisted | Unauthenticated / Unauthenticated / PermissionDenied / OK |
| 5a | HTTP | PC (local, C#) | C# broker + C# clients | ids 1–2 delivered | — (C# HTTP broker not restart-tested) | no token → 401 |
| 5b | HTTP | PC (local, Go) | Go broker + Go clients | ids 1–2 delivered | id 3 after restart | 401 / 403 |
| 6 | gRPC | PC (local, Go) | Go broker + Go clients | ids 1–2 delivered | id 3 after restart | Unauthenticated / PermissionDenied |
| 7 | gRPC | PC (C#) | Go phone publisher + subscriber | ids 1–2 delivered | restart → id 3 | Unauthenticated / PermissionDenied |
| 8 | gRPC | Phone (Go) | C# PC publisher + subscriber | ids 1–2 delivered | — | — |
| 9 | HTTP | Phone (Go) | C# PC publisher + subscriber | ids 1–2 delivered | — | no token 401; wrong topic 403 |
| 10 | HTTP | PC (local) | 2 subscribers, one killed | surviving subscriber 3/3; broker still accepts id 4 | — | 401/404 logged, no crash |
| 11 | gRPC | PC (local) | 2 subscribers, one killed | surviving subscriber 3/3 | — | — |

For rows 1–4 the auth column is, in order: no token, unknown token, valid token
on a forbidden topic, valid token on an allowed topic.

## Detailed results

### 1. HTTP broker on the phone, clients on the PC

Commands (phone):

```bash
./lab4-http-broker -addr 0.0.0.0:8080 \
  -data .../part1-http/phone-broker/data -tokens tokens.txt
ssh -T -p 443 -R0:localhost:8080 tcp@a.pinggy.io   # → :45569
```

PC publishers used the relay URL. Ten messages were published concurrently,
five from `PC-A` and five from `PC-B`.

- Publisher IDs: `1,3,5,7,9` (PC-A) and `2,4,6,8,10` (PC-B), no duplicates.
- Subscribers: both `sub1.out.log` and `sub2.out.log` contain all ten messages
  in id order.
- Auth (`auth.txt`): `no-token=401`, `bad-token=401`, `wrong-topic=403`,
  `valid=202` (id 11).
- Restart: `persisted-before-restart.txt` = 11 messages; after restart the
  subscriber received the next publish as `id=12`; `persisted-after-restart.txt`
  = 12 messages, ids 1–12.
- Broker log: `part1-http/phone-broker/broker.log`.
- PC logs: `part1-http/phone-broker-pc-clients/`.

### 2. HTTP broker on the PC, clients on the phone

PC:

```powershell
lab4-http-broker.exe -addr 0.0.0.0:8080 -data ...\pc-broker\data -tokens tokens.txt
ssh ... -p 443 -R0:localhost:8080 tcp@a.pinggy.io   # → :45669
```

Phone publishers published five messages each.

- Publisher IDs: `2,4,5,7,9` (Phone-A) and `1,3,6,8,10` (Phone-B), no duplicates.
- Subscribers: both phone subscribers contain all ten messages in id order.
- Auth (`auth.txt`): 401 / 401 / 403 / 202 (id 11).
- Restart: 11 messages persisted; after restart id 12; 12 messages persisted.
- PC broker log: `part1-http/pc-broker-pc-side/broker.err.log`; data:
  `part1-http/pc-broker-pc-side/data/grades/messages.json`.
- Phone client logs: `part1-http/pc-broker-phone-clients/`.

### 3. gRPC broker on the phone, clients on the PC

Phone:

```bash
./lab4-grpc-broker -addr 0.0.0.0:5000 \
  -data .../part2-grpc/phone-broker/data -tokens tokens.txt
ssh ... -p 443 -R0:localhost:5000 tcp@a.pinggy.io   # → :45627
```

- Publisher IDs: `1,3,5,7,9` (PC-A), `2,4,6,8,10` (PC-B).
- Both PC subscribers received all ten in id order.
- Auth: `missing token` → Unauthenticated, `unknown token` → Unauthenticated,
  wrong topic → PermissionDenied, valid → `Published id=11`.
- Restart: 11 persisted; after restart id 12; 12 persisted.

### 4. gRPC broker on the PC, clients on the phone

PC:

```powershell
lab4-grpc-broker.exe -addr 0.0.0.0:5000 -data ...\pc-broker\data -tokens tokens.txt
ssh ... -p 443 -R0:localhost:5000 tcp@a.pinggy.io   # → :39357
```

- Publisher IDs: `1,4,6,8,10` (Phone-A), `2,3,5,7,9` (Phone-B).
- Both phone subscribers received all ten in id order.
- Auth: missing/unknown → Unauthenticated; wrong topic → PermissionDenied;
  valid → id 11.
- Restart: 11 persisted; id 12 after restart; 12 persisted.

### 5. C# builds and local HTTP run

All six C# projects build with .NET SDK 10.0.403:

```text
http-broker, http-publisher, http-subscriber,
grpc-broker, grpc-publisher, grpc-subscriber  → 0 errors
```

`csharp-build.txt` contains the build transcript. The only warnings are
`CS8632` (nullable annotations outside a `#nullable` context). The C# HTTP
broker was then run with the C# subscriber and publisher:

- `cs hello` → id 1, `cs second` → id 2; both delivered to the C# subscriber;
- publish with no token → HTTP 401.

Files: `part1-http/csharp-local/`.

### 6. C# gRPC broker with Go phone clients

The C# gRPC broker ran on the PC on port 5000, reached from the phone through
the same gRPC relay. The phone's Go publisher and subscriber used topic
`csharpcheck` (token `tok-cs` added to the test `tokens.txt`).

- Two messages → ids 1 and 2; both delivered.
- Auth: missing token → Unauthenticated; token for a different topic →
  PermissionDenied.
- Broker restart: the process was stopped and started again; the next publish
  was id 3 and the new subscriber received it.
- Persisted C# file: `part2-grpc/csharp-local/csharpcheck-messages.json`
  (ids 1–3).

Files: `part2-grpc/csharp-broker-phone-clients/`.

Note: both C# brokers use a `broker-data` directory relative to the working
directory, so the C# HTTP run and an early C# gRPC attempt used the same path
sequentially; the HTTP data was cleared before that attempt. The reported C#
gRPC restart evidence uses the separate `csharpcheck` topic and its own
persisted file, so the earlier `grades` data is not used as evidence. The C#
broker writes request/delivery lines to its console; the retained evidence for
this row is the client output and `csharpcheck-messages.json`.

### 7. C# gRPC clients with the Go phone broker

The PC's C# publisher and subscriber connected to the phone's Go gRPC broker
through the phone relay on topic `csharpcheck`:

- C# publisher: ids 1 and 2;
- C# subscriber: both messages in order.

Files: `part2-grpc/go-broker-csharp-clients/`; the phone broker data is
`part2-grpc/phone-broker/data/csharpcheck/messages.json`.

### 8. C# HTTP clients with the Go phone broker

The PC's C# HTTP publisher and subscriber connected to the phone's Go HTTP
broker through a second phone HTTP relay, on topic `csharpcheck`:

- C# publisher: `202 Accepted` for ids 1 and 2;
- C# subscriber: both messages in order;
- auth: no token → 401, token for a different topic → 403.

Files: `part1-http/go-broker-csharp-clients/`; the phone broker data is
`part1-http/phone-broker/data/csharpcheck/messages.json`.

### 9. Local runs (same release)

The current Go binaries were also run locally on the PC before the cross-device
runs, for both contracts:

- HTTP: ids 1–2, 401/403, restart id 3;
- gRPC: ids 1–2, Unauthenticated/PermissionDenied, restart id 3.

Files: `part1-http/pc-local/`, `part2-grpc/pc-local/`. A phone-local smoke run
used the same binaries and produced HTTP ids 1–2, 401/403 and restart id 3, and
gRPC ids 1–2; that run is summarized in the test-session history rather than
kept as a separate evidence folder.

### 10. Subscriber drop and rejected requests

A local resilience check started two subscribers on one topic, stopped one of
them, and then published three messages. The broker logged "Subscriber gone"
and the surviving subscriber received all three messages. The HTTP run also
sent an unauthorized publish (401) and an unknown path (404), then published
again successfully as id 4; the broker did not crash. The gRPC broker likewise
delivered all three messages after the drop. Files: `part1-http/resilience/`,
`part2-grpc/resilience/`.

## Reproduce

1. Build the Go binaries on the phone (`go build` in each `go/` folder) and on
   the PC (same, for `windows/amd64`), or use the phone build tree's
   `dist/linux-arm64/` and the PC's `dist/win-test/`.
2. Start a broker with `-addr 0.0.0.0:8080` (HTTP) or `:5000` (gRPC), a data
   directory and `tokens.txt`.
3. If the hosts cannot accept inbound TCP, start a Pinggy remote forward for the
   broker port and use the returned `tcp://host:port` as the client address
   (HTTP clients use `http://host:port`; gRPC clients use `host:port`, or
   `http://host:port` for the C# `GrpcChannel`).
4. Start two subscribers, publish five messages from each of two publishers in
   parallel, then run the auth and restart checks.
5. Compare the subscriber line counts, the publisher ids and the persisted
   `messages.json` with the tables above.
