# Lab 4 — Message Broker (HTTP + gRPC)

Defense notes and design answers: [KNOWLEDGE.md](./KNOWLEDGE.md).
Written report: [report/report.pdf](./report/report.pdf) (LaTeX source in
[report/report.tex](./report/report.tex)).

A message broker between publishers and subscribers. Publishers know only the
broker; subscribers know only the broker. Two parts, same tasks.

<<<<<<< Updated upstream
=======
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

The menu also has a "New topic" option (`run-lab4 topic http|grpc`) that adds a topic with its publisher,
token and, optionally, a user who reads it, while the broker runs. Inside any of the four publishers,
`/login <token>` changes the token and `/topic <name>` changes the topic without a restart; lines that
start with `/` are not sent (`//` sends one `/`), and a refused publish says what to type next.

>>>>>>> Stashed changes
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
<<<<<<< Updated upstream
token: `<token> <publisher> <topic1,topic2>`. `tokens.example.txt` in this folder holds the
sample tokens for the lab. The real `tokens.txt` is not in Git, so copy the sample into
the folder you start a broker from, as the steps below show.
=======
publisher: `<secret> <publisher> <topic1,topic2>`. The secret is a salted hash of the token,
never the token itself (see "Hashed tokens" below). `tokens.example.txt` in this folder holds
the sample publishers of the lab (`teacher_Tch9xQ2mLpR4` and `phone_Phn7kR2wZa3B`, as hashes). The real
`tokens.txt` is not in Git, so copy the sample into the folder you start a broker from, as the
steps below show.
>>>>>>> Stashed changes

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
tabs between the fields are accepted. The C# brokers got the same change but have not been
compiled or run since; the Go brokers were tested.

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

<<<<<<< Updated upstream
=======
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
pbkdf2-sha256$600000$<salt, base64>$<key, base64>  grades,news
```

A line holds **no name**: a token and the topics it may use, nothing else. The broker knows the publisher
by an id, `id-` and 16 hex digits, derived from the stored secret. That id is what `list` shows, what owns a
topic (`owner.txt`), and what a subscriber prints as the sender. The older line `<secret> <name> <topics>` still
works; its name is the id until `hash` or `rotate` gives the line a new secret.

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
<label>_<secret> <topic1,topic2>         (or * for every topic)
```

The account's token is `<label>_<secret>`, for example `reader_Rd5tV8nBqC2d` (grades and news) or
`all_Al3pQ9wXeM6k` (every topic). A publisher token is refused on a read with 401: the two kinds do not mix.

The account token is separate from the publisher tokens, is stored as a hash like them, and only allows reading. `subscribers.example.txt` in this
folder holds two sample accounts; copy it next to `tokens.txt` as `subscribers.txt`, or create accounts with the admin
commands below. Without the file the accounts are simply off.

- Pass the token as the fourth argument: `subscriber <broker> <topic>[,<topic>...] <name or -> <token>`
  (HTTP `Authorization: Bearer <token>`, gRPC `authorization` metadata). With a token no state file is used.
- Example: `subscriber http://127.0.0.1:8080 grades,news - reader_Rd5tV8nBqC2d` gets grades and news; `subscriber http://127.0.0.1:8080 '*' - all_Al3pQ9wXeM6k` gets every topic, including topics made later. The reader token asking for sports gets 403.
- The broker stores, per account and topic, the id of the last message the subscriber **acknowledged**, in
  `broker-data/.positions/<id>.json`, where `<id>` is the account's id derived from its secret (written through a temporary file, flushed, then renamed; the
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
  after a token rotation: the owner is the publisher's id, which comes from its secret, and `rotate` moves the ownership to the new id. Removing the publisher's line ends that access.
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
- `broker admin subscribers reset <id> <topic>` moves that topic's position to the newest message now.
  `reset <id>` without a topic forgets every position, so the next login starts from now.

### Managing publishers, accounts and topics: the admin commands (optional, beyond the assignment)

Every broker (Go and C#, HTTP and gRPC) has an `admin` command that edits the tokens file and the
accounts file. It is a command on the server, not a network interface, so the API tables below
and the gRPC contract are unchanged. The running broker reads both files at every use, so a change
applies at once:

```
broker admin [-tokens tokens.txt] [-subscribers subscribers.txt] [-data broker-data] <group> <command> ...

  publishers  list [--full] | add <topics|*> [token] | remove <id>
              | grant <id> <topics> | revoke <id> <topics> | rotate <id> | hash
  subscribers list [--full] | add [topics|*] [token] | remove <id>
              | grant | revoke | rotate        (as for publishers)
              | rewind <id> <topic> <message-id> (replay everything after that id next time)
              | reset <id> [topic]              (forget the stored position)
              | hash                            (store the plain-text secrets as hashes, drop names)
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
- `<id>` is the id that `list` shows (`id-` and 16 hex digits; an older line shows its name). Topic names are
  1–64 letters, digits, `_` or `-`; a token is 8–128 characters without spaces. A token that is already used,
  an unknown id and revoking the last topic are errors with exit code 1. The older form `add <name> <topics>` is
  refused: its topics would be read as a token.
- `rotate` and `hash` give a line a new secret, so a new id: the topics it owns and its account's positions move
  to the new id, and the command prints it. Nothing has to be restarted; the broker reads both files and the
  owner files at every use.
- The files are changed line by line: comments and other lines stay as they are, line endings are kept, and the
  result is written through a temporary file. Stored messages are never touched.

>>>>>>> Stashed changes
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
dotnet run --project part1-http/publisher -- http://localhost:8080 grades teacher teacher_Tch9xQ2mLpR4
```

Go clients (from `part1-http/go`):

```powershell
go run ./subscriber http://localhost:8080 grades
go run ./publisher http://localhost:8080 grades teacher teacher_Tch9xQ2mLpR4
```

API:

| Request | Result |
|---|---|
| `POST /topics/{topic}/messages` | 202 Accepted, message with id/time |
| `GET /topics/{topic}/stream` | 200 OK, open response with new messages |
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
dotnet run --project part2-grpc/publisher -- http://localhost:5000 grades teacher teacher_Tch9xQ2mLpR4
```

Go clients (from `part2-grpc/go`; they take `host:port`, not a URL):

```powershell
go run ./subscriber localhost:5000 grades
go run ./publisher localhost:5000 grades teacher teacher_Tch9xQ2mLpR4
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

<<<<<<< Updated upstream
=======
- Round 8 (name-free token lines; one Linux machine in the build container, .NET SDK 10.0.116; not yet run on
  Windows or with two devices). The suite (`tests/lab4_suite.py`) has 366 checks: 365 passed in the full run, and the one
  that failed was a bad `Host` header in the test's raw 408 request (the C# HTTP broker answers `404` to a `Host` that
  does not match the address it listens on); after the fix the robustness phase passes 42 of 42 on both brokers. The
  C# coverage tests of the HTTP and the gRPC broker each pass 1 of 1. `run-lab4.sh demo` passes 44 of 44 for both
  protocols. `live.py` is updated but was not run (it starts processes with Windows-only flags).
  A topic created by a `*` publisher is followed by a `*` subscriber without a restart (the `wildcard` phase checks this
  on all four broker and client pairs), and a token added to the file while the broker runs works on the next publish
  (the demo checks this).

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
>>>>>>> Stashed changes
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

## Interactive Mode (Beyond the Assignment)

The interactive feature is an **opt-in extension** that lets subscribers and publishers manage their
topic subscriptions and entered topics at runtime, without restarting the broker or the clients.
All defaults are unchanged: a broker started without the flag behaves exactly as before, and a
plain subscriber or publisher without the interactive flag works as the assignment requires.

### Broker flag

- `-open-registration` — enables the self-service endpoints (`/accounts/register`,
  `/accounts/login`, `/subscriptions`, `/publishers/topics/...`). The flag is optional;
  without it the interactive endpoints return 404. The broker still reads `tokens.txt` and
  `subscribers.txt` on every use, so admin-created accounts and tokens work immediately.

### Client flags

- Subscriber: `-interactive` — starts the subscriber in interactive mode. It prints a prompt
  and accepts slash commands.
- Publisher: `-interactive` — starts the publisher in interactive mode. It prints a prompt
  and accepts slash commands.

### Broker endpoints (enabled by `-open-registration`)

| HTTP | gRPC | Purpose |
|---|---|---|
| `POST /accounts/register` | `RegisterAccount` | Create a subscriber or publisher account; returns a token and identity. Body: `{"password": "...", "topics": "grades,news", "publisher": false}` |
| `POST /accounts/login` | `LoginAccount` | Verify a token and return its type, identity and allowed topics. Body: `{"token": "..."}` |
| `GET /subscriptions` | `ListSubscriptions` | List the topics the account is currently subscribed to. |
| `PUT /subscriptions/<topic>` | `SubscribeTopic` | Subscribe the account to a topic (if allowed by its grant list). |
| `DELETE /subscriptions/<topic>` | `UnsubscribeTopic` | Unsubscribe from a topic (position is kept; the next subscription resumes from it). |
| `POST /publishers/topics/<topic>` | `EnterTopic` | Mark that the publisher is actively publishing to this topic (live stream starts). |
| `DELETE /publishers/topics/<topic>` | `LeaveTopic` | Mark that the publisher left the topic (position kept; re-enter resumes live stream). |

All endpoints require a valid token in the `Authorization: Bearer <token>` header (HTTP) or
`authorization` metadata (gRPC). Subscriber endpoints accept subscriber account tokens;
publisher endpoints accept publisher tokens. A refused token returns 401 / `Unauthenticated`;
a topic not in the account's grant list returns 403 / `PermissionDenied`.

### Slash commands (interactive clients)

**Subscriber** (`subscriber -interactive`):

| Command | Effect |
|---|---|
| `/sub <topic>` | Subscribe to a topic (if allowed by the account's grant list). |
| `/unsub <topic>` | Unsubscribe from a topic; the broker keeps the position, so the next `/sub` resumes from it. |
| `/topics` | List currently subscribed topics and all broker topics. |
| `/quit` | Exit the program. |

**Publisher** (`publisher -interactive`):

| Command | Effect |
|---|---|
| `/enter <topic>` | Enter a topic (starts the live stream to subscribers of that topic). |
| `/leave <topic>` | Leave a topic (stream stops; re-enter restarts the live stream without a process restart). |
| `/use <topic>` | Switch the default topic for subsequent messages. |
| `/topics` | List entered topics and all broker topics. |
| `/login <token>` | Change the publisher token. |
| `/quit` | Exit the program. |

Lines that start with `/` are commands and are not sent. A line starting with `//` sends a
single `/` as a message.

### Behavior

- **Opt-in**: the feature is off by default. A broker without `-open-registration` does not
  expose the endpoints; a client without `-interactive` runs in the original non-interactive
  mode. All existing scripts, tests and demos work unchanged.
- **Positions preserved**: when a subscriber unsubscribes (`/unsub`) or a publisher leaves
  (`/leave`), the broker keeps the account's acknowledged position for that topic. The next
  subscription or re-enter resumes the live stream from that position without restarting the
  client or the broker.
- **Live stream restart**: `/leave` followed by `/enter` on the same topic restarts the
  live delivery immediately; the process stays running.
- **No new state required**: the broker stores active subscriptions and entered topics in
  `broker-data/.positions/subscriptions_<id>.txt` and `entered_<id>.txt`, written atomically
  through temporary files, so the information survives a broker restart.

### Test coverage

The automated suite (`tests/lab4_suite.py`) was extended with an `interactive` phase that
exercises the endpoints and slash commands against all four broker/client combinations
(Go/C# broker with Go/C# client, HTTP and gRPC). The phase checks registration, login,
subscribe/unsubscribe, enter/leave, position preservation, and live stream restart.

