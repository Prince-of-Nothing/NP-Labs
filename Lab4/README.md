# Lab 4 — Message Broker (HTTP + gRPC)

Defense notes and design answers: [KNOWLEDGE.md](./KNOWLEDGE.md).
Written report: [report/report.pdf](./report/report.pdf) (LaTeX source in
[report/report.tex](./report/report.tex)).

A message broker between publishers and subscribers. Publishers know only the
broker; subscribers know only the broker. Two parts, same tasks.

## Quick start: one command

Go 1.26 or later is needed once, to build the six programs. Nothing is installed.

- Linux, macOS or Git Bash on Windows, from the repository root: `./run-lab4.sh demo`
  (`chmod +x run-lab4.sh` once, or `bash run-lab4.sh demo`). Without `demo` it shows a menu.
- Windows, from the repository root: `run-lab4.cmd demo`, or double-click `run-lab4.cmd` for the menu.

The runner builds the programs for your computer into `dist/<system>-<processor>`, copies the
sample tokens and accounts (`tokens.example.txt`, `subscribers.example.txt`) into its work folder on the
first run, runs the complete demo and prints PASS or FAIL for every check. The commands for single
brokers, subscribers, publishers and the admin commands are in [RUN-LAB4.md](../RUN-LAB4.md). The
automated tests are in `tests/lab4_suite.py`, described there too.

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
publisher: `<secret> <publisher> <topic1,topic2>`. The secret is a salted hash of the token,
never the token itself (see "Hashed tokens" below). `tokens.example.txt` in this folder holds
the sample publishers of the lab (`tok-teacher` and `tok-phone`, as hashes). The real
`tokens.txt` is not in Git, so copy the sample into the folder you start a broker from, as the
steps below show.

A broker started without a readable tokens file refuses every publish (401 for HTTP,
`Unauthenticated` for gRPC).

The file is read again on every publish, so you can add, remove or change a token (or its
topic list) while the broker runs, with no restart. Each broker prints the full path of the
file at startup and writes a log line each time the content changes
(`Tokens file loaded: <path> (N entries, M in plain text, K lines skipped)`) or the file cannot be read.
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

The optional subscriber accounts (see below) use a second file of the same kind, `subscribers.txt`:
Go brokers `-subscribers <path>`; C# HTTP broker a third argument; C# gRPC broker the
`SUBSCRIBERS_FILE` environment variable. A missing file only switches the accounts off.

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

### Hashed tokens (optional, beyond the assignment)

The secrets in `tokens.txt` and `subscribers.txt` are stored as salted PBKDF2-HMAC-SHA256 hashes:

```
pbkdf2-sha256$600000$<salt, base64>$<key, base64>  teacher grades,news
```

- The admin commands make the hash. `publishers add` and `rotate` print the token once, when it is made,
  and store only the hash; a later `list` shows `hashed`. A token given on the command line is hashed the same way.
- 600 000 iterations (the OWASP 2023 figure for PBKDF2-HMAC-SHA256). The iteration count and the salt are in
  the line, so the count can be raised later without changing the tokens.
- The comparison is done in constant time. Each broker hashes a presented token once per version of the file
  and remembers the match; an edit, a rotation or a removal empties that memory, so the next publish sees it.
- An older file with plain-text tokens keeps working, and the broker logs a warning. `broker admin publishers hash`
  (and `subscribers hash`) stores those tokens as hashes without changing them, so clients need no new token.
- Limit: an unknown token is checked against every hashed line, about 70 ms per line on the Go broker. That is
  fine for a class of a few publishers; a production broker would store a public key id with each line.

### Subscriber accounts: the broker remembers what you missed (optional, beyond the assignment)

The named-subscriber catch-up above keeps its position in a file on the subscriber's computer. A
subscriber that is only a session on a different computer each time has no such file, so the broker
can keep the position instead. This is an **account**: a line in `subscribers.txt` next to `tokens.txt`,

```
<secret> <account> <topic1,topic2>       (or * for every topic; the topics may be left out)
```

The account token is separate from the publisher tokens, is stored as a hash like them, and only allows reading. `subscribers.example.txt` in this
folder holds two sample accounts; copy it next to `tokens.txt` as `subscribers.txt`, or create accounts with the admin
commands below. Without the file the accounts are simply off.

- Pass the token as the fourth argument: `subscriber <broker> <topic>[,<topic>...] <name or -> <token>`
  (HTTP `Authorization: Bearer <token>`, gRPC `authorization` metadata). With a token no state file is used.
- The broker stores, per account and topic, the id of the last message the subscriber **acknowledged**, in
  `broker-data/.positions/<account>.json` (written through a temporary file, flushed, then renamed; the
  dot keeps the folder from ever being taken for a topic). The subscriber acknowledges each message after
  it has printed it: HTTP `POST /topics/<topic>/ack` with `{"id":N}` (204), gRPC `Ack(AckRequest{topic,id})`.
  Positions never move back, so a late acknowledgement cannot undo a newer one.
- When the account subscribes again, the broker sends every message after its position first, then the
  live ones, under the same topic lock as the named catch-up, so there is no gap and no duplicate. The
  broker answers with the headers `X-Account` and `X-Resume-After` (gRPC `account`, `resume-after`).
- The first start of an account follows from the topic's newest id and stores it (the same rule as a
  named subscriber), so a session that starts before anything was published still gets the first message.
- Delivery to an account is **at least once**: a crash between printing a message and acknowledging it
  repeats that one message and never loses one.
- An unknown account token is 401 (`Unauthenticated`); a topic outside the account's list is 403
  (`PermissionDenied`). A plain subscriber (no token) and the named subscriber with a state file work as
  before, and the default stays live-only.
- The messages are the ones the broker already stores (the archive); nothing is kept twice. To forget
  a position, or move it back, use the admin commands below.

### Topic creation and ownership: `*` (optional, beyond the assignment)

A publisher can name a topic that does not exist yet, if its line lists `*`:

```
<secret> ana *            ana may create any new topic; she owns the topics she creates
<secret> teacher grades   teacher may publish to grades, as in the assignment
```

- A topic is created by its first message. The publisher that creates it through `*` becomes its **owner**,
  written to `broker-data/<topic>/owner.txt`, so it survives a restart. The owner keeps publishing to it, also
  after a token rotation (the owner is the publisher's name, not the token). Removing the publisher's line ends that access.
- A topic named in a publisher's list (`grades`) is created by its first message as before, and has no owner.
- For a topic that already exists, the token must list it or belong to its owner; otherwise the answer is 403
  (`PermissionDenied`). A topic that does not exist is created only for a publisher whose line lists `*`; for anyone
  else the answer is 403 and no folder is made.
- Checks come before anything is stored: a publish with an empty body or a bad topic name is 400 (`InvalidArgument`
  over gRPC) and creates nothing. Two `*` publishers that race for the same new name: one creates it, the other gets 403.
- `*` gives the right to create a topic, not the right to read or write what someone else created.
- Decision taken for this lab: `*` applies only to the publishers whose line says so, not to every token holder.

### Subscriber accounts with `*`: follow every topic, and log in again (optional, beyond the assignment)

An account whose line lists `*` (`subscribers add bob '*' <token>`) follows **every** topic of the broker:
the topics that exist and the ones created later. Give the topic argument as `*`:

```
subscriber http://localhost:8080 '*' - <bob's token>
```

- The subscriber reads the topic list every two seconds and starts a follower for each topic it has not seen,
  so a topic created later (by the publisher's `*`, or by an admin) is followed live. It runs until Ctrl+C.
- **Login** (the account token) is checked when each stream opens. The first login of an account starts every
  topic that exists at that moment from its newest message, so the account sees no old messages, as before.
  A topic that appears after that is read from its first message: the account missed all of it.
- **Closed and started again**: the subscriber logs in again on every topic and receives what it missed, in
  order, once. Each message is acknowledged after it is printed, so a message is not sent twice (at least once if
  a crash happens between printing and acknowledging).
- The broker's files hold the positions of the account (`broker-data/.positions/<account>.json`, the newest id
  it acknowledged per topic) and the messages (`broker-data/<topic>/messages.journal` and `messages.json`). The
  secret in `subscribers.txt` stays a hash.
- **Errors are said in words.** An unknown account token prints `Login refused: the broker does not know this
  account token (401)` (Unauthenticated over gRPC), says how to fix it with `broker admin subscribers add`, and the
  subscriber exits with code 1. A topic the account may not read prints `This account may not read topic=... (403)`
  once and is not tried again.
- `broker admin subscribers reset <name> <topic>` moves that topic's position to the newest message now.
  `reset <name>` without a topic forgets every position, so the next login starts from now.

### Managing publishers, accounts and topics: the admin commands (optional, beyond the assignment)

Every broker (Go and C#, HTTP and gRPC) has an `admin` command that edits the tokens file and the
accounts file. It is a command on the server, not a network interface, so the API tables below
and the gRPC contract are unchanged. The running broker reads both files at every use, so a change
applies at once:

```
broker admin [-tokens tokens.txt] [-subscribers subscribers.txt] [-data broker-data] <group> <command> ...

  publishers  list [--full] | add <name> <topics|*> [token] | remove <name>
              | grant <name> <topics> | revoke <name> <topics> | rotate <name> | hash
  subscribers list [--full] | add <name> [topics|*] [token] | remove <name>
              | grant | revoke | rotate        (as for publishers)
              | rewind <name> <topic> <id>      (replay everything after <id> next time)
              | reset <name> [topic]            (forget the stored position)
              | hash                            (store the plain-text secrets as hashes)
  topics                                        (the stored topics, their sizes and owners, read-only)
```

Go: `go run ./broker admin publishers list`. C# HTTP: `dotnet run -- admin publishers list` (the C#
HTTP broker's own arguments are the listen prefix, then the tokens file and the accounts file).
C# gRPC: `dotnet run -- admin publishers list`. The four brokers print the same text. The options may be written
`-tokens` or `--tokens`; the defaults are `tokens.txt`, `subscribers.txt` and `broker-data` in the current folder
(the C# ones also read `TOKENS_FILE` and `SUBSCRIBERS_FILE`).

- `add` (when no token is given) and `rotate` make a random token (`tok-` or `sub-` and 32 hex digits) and print it once;
  `list` shows `hashed` for every stored secret (a plain-text token from an older file is shown masked).
- `*` in a publisher's topic list lets the publisher create topics that do not exist yet; see the next section.
- Names are 1–32 letters, digits, `_` or `-`; topic names the same (up to 64); a token is 8–128 characters
  without spaces. Duplicates, unknown names and revoking the last topic are errors with exit code 1.
- The files are changed line by line: comments and other lines stay as they are, line endings are kept, and the
  result is written through a temporary file. Stored messages are never touched.

## Part 1 — HTTP

C# broker (run from `part1-http/broker`, where the token file goes):

```powershell
cd part1-http/broker
copy ..\..\tokens.example.txt tokens.txt
dotnet run -- http://localhost:8080/            # optional 2nd and 3rd argument: tokens file, accounts file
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
| `POST /topics/{topic}/ack` | 204, optional: an account subscriber acknowledges the message `{"id":N}` (see "Subscriber accounts") |

- Input rules (both languages): a topic name is 1–64 letters, digits, `_` or `-` (anything else is 400, and a
  topic that is only subscribed to creates no folder); a publish needs a JSON body with a non-empty `body`
  (400 otherwise), at most 1 MiB (413); a wrong method on a known path is 405 with an `Allow` header.
  A publisher that is too slow sending its body gets 408 (Go and C#: 30 seconds, `Connection: close`), and a broken connection never
  stops the broker. Ctrl+C stops the broker with a log line and exit code 0, and a port that is already in
  use ends it with a clear error and exit code 1.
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
- Tokens: missing or unknown token → 401 + `WWW-Authenticate: Bearer`; a topic the token may not use → 403
  (see "Topic creation and ownership" for `*`).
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
dotnet run                 # port 5000; another port: dotnet run -- 5001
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
- `Ack` (optional, beyond the lab's contract) is an extra unary call used by account subscribers; the
  three lab calls and the message fields are unchanged. A publish needs a non-empty `body` (`InvalidArgument`).
- Keepalive: both brokers ping each client every 30 seconds and close a connection that does
  not answer, so a dead subscriber is removed. Ctrl+C stops the broker with a log line.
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

- Round 7 (the Windows PC; code of this round): the suite passes **353 of 354** on the first full run, the
  one failure being the C# HTTP broker's Ctrl+Break exit, which was then fixed; the robustness phase passes 42 of 42
  after the fix. The new `wildcard` phase (subscriber accounts with `*`: login, follow a topic created later, close,
  replay on every topic, files, refused tokens) passes **88 of 88** on all four broker and client pairs. A live
  walkthrough of the four brokers passes 46 of 46 checks, and the 408 on both HTTP brokers. Coverage and the video:
  `Lab4/evidence/round-7-live-test/`.

- Round 6 (the Windows PC: Windows 11, Go 1.27.4, .NET SDK 10.0.404; code of this round):
  `tests/lab4_suite.py` passes **266 of 266** checks: the admin CLI (Go and C# print the same lists), the HTTP input rules
  and robustness on both brokers (including the 408 for a slow body on both), two publishers into one topic (HTTP and
  gRPC), a stalled subscriber, accounts with every broker and client pair, topic creation and ownership (HTTP and gRPC,
  both brokers, a race and a restart), and hashed secrets (each broker reads the file written by the other language's
  admin; plain-text tokens still work until `publishers hash`). The suite needs a small signal shim on Windows (its
  header explains it); it has not been run on Linux since the creation and hashing phases were added.
  The guided demo passes **44 of 44** for both protocols with `run-lab4.cmd demo both` (PowerShell) and with
  `run-lab4.sh demo both` under Git Bash on the same PC. All six C# projects build with 0 warnings.
- Two publishers on one topic: 20 messages, ids 1–20 unique, no loss.
- Two subscribers: both receive both messages in order.
- Restart keeps messages and continues ids (1,2 → restart → 3).
- HTTP auth 401/403/202; gRPC Unauthenticated/PermissionDenied/OK.
- Round 5 (one Linux machine; C# built with .NET SDK 10.0.115, none of this was run on Windows):
  all six C# projects build with 0 warnings; the HTTP robustness suite passes 32/32 (Go) and 34/34 (C#);
  the account and admin suite (53 checks) passes on all eight broker/client pairs (Go or C# broker with a Go or
  C# subscriber, HTTP and gRPC), including two publishers with different tokens writing 30 messages each into
  one topic at the same time (one subscriber got all 60, each publisher's in order, ids 1–72 without gaps);
  the acknowledgement checks pass on all four brokers (12/12 gRPC, 16/16 HTTP); the named-subscriber race
  (publishing while a subscriber resumes) gives exactly ids 6–300 on the C# brokers; `run-lab4.sh demo both` passes 34 checks.
- Not run in round 6: the bash runner on a real Linux or macOS machine (no Linux or Docker runtime was available on the
  PC, so Git Bash on Windows was used for it), the arm64 binaries, and the two-device run with the round 6 code.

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

