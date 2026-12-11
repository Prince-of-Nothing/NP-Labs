# Lab 4 — Message Broker (HTTP + gRPC)

Defense notes and design answers: [KNOWLEDGE.md](./KNOWLEDGE.md).
Written report: [report/report.pdf](./report/report.pdf) (LaTeX source in
[report/report.tex](./report/report.tex)).

A message broker between publishers and subscribers. Publishers know only the
broker; subscribers know only the broker. Two parts, same tasks.

## Layout

- `part1-http/broker` — HTTP broker on `HttpListener` (no web framework).
- `part1-http/publisher`, `part1-http/subscriber` — console clients.
- `part2-grpc/broker` — gRPC broker (`Grpc.AspNetCore`).
- `part2-grpc/publisher`, `part2-grpc/subscriber` — gRPC console clients.
- `part2-grpc/proto/broker.proto` — shared contract.
- `part1-http/go`, `part2-grpc/go` — Go implementations (stdlib HTTP,
  `google.golang.org/grpc`).

## Before you run: the tokens file

Publishing needs a token. The brokers read the tokens from `tokens.txt`, one line per
token: `<token> <publisher> <topic1,topic2>`. `tokens.example.txt` in this folder holds the
sample tokens for the lab. The real `tokens.txt` is not in Git, so copy the sample into
the folder you start a broker from, as the steps below show.

A broker started without a readable tokens file refuses every publish (401 for HTTP,
`Unauthenticated` for gRPC).

The file is read again on every publish, so you can add, remove or change a token (or its
topic list) while the broker runs, with no restart. Each broker prints the full path of the
file at startup and writes a log line each time the content changes
(`Tokens file loaded: <path> (N tokens, M lines skipped)`) or the file cannot be read.
If a change seems to have no effect, compare that path with the file you edited: the
default `tokens.txt` is looked up in the folder you start the broker from, so every broker
folder has its own copy and editing another copy changes nothing. UTF-8 (with or
without a BOM), UTF-16 (what Windows PowerShell 5 writes with `>`), Windows line endings and
tabs between the fields are accepted. Both the Go and the C# brokers were tested after this
change (the C# ones on Linux with .NET SDK 10.0.115, not on Windows).

Where each broker looks for the file:

- Go brokers: `-tokens <path>`; default `tokens.txt` in the folder you start from.
- C# HTTP broker: a second argument after the address; default `tokens.txt` in the folder you start from.
- C# gRPC broker: the `TOKENS_FILE` environment variable; default `tokens.txt` in the folder you start from.

## Following several topics

Every subscriber (Go and C#, HTTP and gRPC) takes one topic or several, separated by commas
and without spaces: `grades` or `grades,news`. It opens one stream per topic, and each
message is shown as `[topic] sender: body`. When a stream ends the line
`Stream ended: topic=<name>` is printed, and the program exits when all streams have ended.
Any number of subscribers can follow the same topic at the same time.

### Catching up after being away (optional, beyond the assignment)

The assignment says a subscriber receives the messages published after it subscribes, and a
plain subscriber does exactly that, also after a broker restart. A subscriber that is given a
**name** as a third argument additionally receives what it missed while it was not connected:

```
subscriber http://localhost:8080 grades,news phone      (Go; the C# one takes the same arguments)
```

- The subscriber keeps the id of the last message it printed, per topic, in
  `subscriber-<name>.state` in the current folder (one line per topic, first line `broker <address>`).
  The id is written after the message is printed, so a crash repeats one message and never loses one.
- On the next start with the same name it asks the broker for the messages after that id. The broker
  sends them first, then the live ones, with no gap and no duplicate. It prints
  `Resuming topic=grades after id 12: 3 missed message(s) first`.
- The first start of a name has nothing saved: it follows from the topic's newest id
  (`First start of "phone" on topic=grades: following from id 12`) and saves that, so the
  messages published before its first message arrives are not lost either.
- A state file written for another broker address is ignored. If the saved id is higher than the
  topic's newest id (the broker's data was deleted), the broker sends everything it has and says so.
- Wire format: HTTP `GET /topics/<topic>/stream?client=<name>&after=<id>` (`after` and `client` are
  optional; a bad `after` is 400); gRPC `SubscribeRequest{topic, client, optional after_id}`. Both answer
  with the topic's newest id when the subscription started (HTTP header `X-Last-Id`, gRPC response
  header `last-id`). `client` is only used in the broker log. Without `after` nothing changes.
- This needs no broker state per subscriber: the broker already keeps every message of a topic.

## Part 1 — HTTP

C# broker (run from `part1-http/broker`, where the token file goes):

```powershell
cd part1-http/broker
copy ..\..\tokens.example.txt tokens.txt
dotnet run -- http://localhost:8080/
```

Go broker (run from `part1-http/go`, needs Go 1.24 or later):

```powershell
cd part1-http/go
copy ..\..\tokens.example.txt tokens.txt
go run ./broker -addr :8080
```

Subscriber and publisher, from this folder (either language, either broker):

```powershell
dotnet run --project part1-http/subscriber -- http://localhost:8080 grades
dotnet run --project part1-http/publisher -- http://localhost:8080 grades teacher tok-teacher
```

Go clients (from `part1-http/go`):

```powershell
go run ./subscriber http://localhost:8080 grades
go run ./publisher http://localhost:8080 grades teacher tok-teacher
```

API:

| Request | Result |
|---|---|
| `POST /topics/{topic}/messages` | 202 Accepted, message with id/time |
| `GET /topics/{topic}/stream` | 200 OK, open response with new messages (optional `?client=<name>&after=<id>`: the messages after `id` first) |
| `GET /topics` | 200 OK, topics and sizes |

- Publish saves the message, queues it and answers at once; a background delivery
  task queues it for every subscriber of the topic, in order, and each subscriber's own
  thread writes it out.
- A subscriber that disappears does not stop delivery to the others. It is removed when a
  write to it fails. A slow subscriber keeps its messages and does not hold up the others.
  The Go broker also removes a subscriber whose write stalls for 30 seconds. The C# broker has
  no write timeout, so a subscriber that never reads again stays until its connection fails.
- Restart: each accepted message is appended to `broker-data/<topic>/messages.journal` and
  flushed to disk before the publish is answered; a failed write answers 500 and the message is
  dropped. Every 100 messages the topic is written to `messages.json` through a temp file and
  renamed over the old one, and the journal is emptied. On start the broker loads `messages.json`,
  replays the journal lines it does not hold yet, and continues the ids. A last journal line cut
  short by a crash is dropped. If `messages.json` cannot be read, or the journal has a damaged line
  or an id gap, the broker logs an error and refuses publishes to that topic (500 / `Internal`), so
  no file is overwritten.
- Tokens: missing or unknown token → 401 + `WWW-Authenticate: Bearer`; wrong topic → 403.
  The sender is the token's owner; a `sender` field in the body is ignored.
- Default prefix is `http://localhost:8080/` so it runs without Administrator.
  To accept LAN connections on Windows, run once as Administrator:
  `powershell -ExecutionPolicy Bypass -File enable-lan-http.ps1` (adds the
  `HttpListener` URL ACL and the firewall rule), then start the broker with
  `http://+:8080/` (on Linux/Docker `http://+:8080/` works directly).

## Part 2 — gRPC

C# broker (run from `part2-grpc/broker`, where the token file goes):

```powershell
cd part2-grpc/broker
copy ..\..\tokens.example.txt tokens.txt
dotnet run
```

Go broker (run from `part2-grpc/go`, needs Go 1.26 or later; `go.mod` says so):

```powershell
cd part2-grpc/go
copy ..\..\tokens.example.txt tokens.txt
go run ./broker -addr :5000
```

Subscriber and publisher, from this folder (either language, either broker):

```powershell
dotnet run --project part2-grpc/subscriber -- http://localhost:5000 grades
dotnet run --project part2-grpc/publisher -- http://localhost:5000 grades teacher tok-teacher
```

Go clients (from `part2-grpc/go`; they take `host:port`, not a URL):

```powershell
go run ./subscriber localhost:5000 grades
go run ./publisher localhost:5000 grades teacher tok-teacher
```

- `Publish` unary, `Subscribe` server-streaming, `ListTopics` unary. Every call is logged.
- No HTTP API in this part (only gRPC).
- Same persistence and delivery rules as Part 1.
- The token travels only in the `authorization` metadata (`Bearer <token>`).
  Missing or unknown token → `Unauthenticated`; topic not allowed → `PermissionDenied`.
- Keepalive: the Go broker pings each client every 30 seconds and closes a connection that does
  not answer, so a dead subscriber is removed.
- Regenerate the Go stubs after editing the proto (the body token field was removed and its
  number reserved):

```powershell
protoc --go_out=pb --go_opt=paths=source_relative `
       --go-grpc_out=pb --go-grpc_opt=paths=source_relative `
       -I ../proto -I <protoc-include> ../proto/broker.proto
```

## Docker

```powershell
docker compose up -d broker-http
docker compose run --rm subscriber-http
docker compose run --rm publisher-http

docker compose up -d broker-grpc
docker compose run --rm subscriber-grpc
docker compose run --rm publisher-grpc
```

## Verified

- Two publishers on one topic: 20 messages, ids 1–20 unique, no loss.
- Two subscribers: both receive both messages in order.
- Restart keeps messages and continues ids (1,2 → restart → 3).
- HTTP auth 401/403/202; gRPC Unauthenticated/PermissionDenied/OK.

**Bonuses:** the Lab 4 sheet has no language bonus. C\# and Go implementations are
provided for both parts as cross-language compatibility (and as extra defense
material), not as a graded bonus.


## Cross-device evidence (2026-11-26)

HTTP: Go broker on the desktop + Go phone and C# desktop publishers/subscribers
(2 publishers, 2 subscribers, ids 1-11, auth 401/403/202, restart id 12).
gRPC: C# broker on the desktop + Go phone and C# desktop clients
(Unauthenticated/PermissionDenied/OK, restart id 12).
See [Lab4/evidence/cross-device-2026-11-26/](./evidence/cross-device-2026-11-26/README.md).


## Post-fix Android/PC run (2026-12-03)

The tested `main` revision (`bbde83e`; later commits are docs/evidence only) was re-tested across an Android phone
(Debian 13 proot, aarch64, Go 1.27.4) and the Windows PC (Go 1.27.0, .NET 10).
Both directions and both contracts were exercised: two publishers and two
subscribers, ids 1-10 unique, both subscribers 10/10 in order, auth
401/401/403/202 (HTTP) and Unauthenticated/Unauthenticated/PermissionDenied/OK
(gRPC), restart id 12 with 12 messages persisted. All six C# projects build; the C# HTTP/gRPC clients and the C# gRPC broker
also interoperate with the Go phone. The LAN hosts refuse inbound TCP, so a Pinggy TCP relay carried the traffic; the
broker code is unchanged.
See [Lab4/evidence/cross-device-android-2026-12-03/](./evidence/cross-device-android-2026-12-03/README.md).


## Two-desktop evidence (2026-11-26)

The brokers ran on the Windows desktop (192.168.1.41) and the clients on both
desktops. In each part **2 publishers and 2 subscribers** (one C# and one Go
on each side) exchanged ten messages, ids 1-10, and both subscribers received
all ten in order:

- **HTTP** (Go broker, 8080): auth 401 + `WWW-Authenticate` / 403 / 202, id 11;
  restart id 12 with 12 messages persisted.
- **gRPC** (C# broker, 5000): Unauthenticated / PermissionDenied / OK, id 11;
  restart id 12 with 12 messages persisted.

With auth on, the stored sender is the token owner. The Go HTTP broker was
fixed during this run to match the C# behaviour. See
[Lab4/evidence/two-desktop-2026-11-26/](./evidence/two-desktop-2026-11-26/README.md).

Fixes made after these runs are in `report/report.tex` (section "Changes after the
two-device run"). They were re-tested across the Android phone and the Windows PC
on 2026-12-03; see
[Lab4/evidence/cross-device-android-2026-12-03/](./evidence/cross-device-android-2026-12-03/README.md).

For a guided local test, use the [manual runner](../RUN-LAB4.md):
`~/run-lab4.sh demo both` on the phone, or `.\run-lab4.ps1 demo both` on Windows.

