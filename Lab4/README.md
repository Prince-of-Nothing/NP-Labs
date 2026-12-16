# Lab 4 — Message Broker (HTTP + gRPC)

Defense notes and design answers: [KNOWLEDGE.md](./KNOWLEDGE.md).
Written report: [report/report.pdf](./report/report.pdf) (LaTeX source in
[report/report.tex](./report/report.tex)).

A message broker between publishers and subscribers. Publishers know only the
broker; subscribers know only the broker. Two parts, same tasks. There is one
implementation of each program: the **brokers are C#**, the **publishers and subscribers are Go**.

## Quick start: three commands

Go 1.26 or later (clients) and the .NET SDK 10 (brokers) are needed once; the runner builds what it needs on the first run.

- Linux, macOS or Git Bash on Windows, from the repository root: `./run-lab4.sh broker`, then `./run-lab4.sh subscriber`
  and `./run-lab4.sh publisher` in other windows (`chmod +x run-lab4.sh` once). `./run-lab4.sh --help` lists the options.
- Windows, from the repository root: `run-lab4.cmd broker`, `run-lab4.cmd subscriber` or `run-lab4.cmd publisher`.

On the first run the runner copies the sample tokens and subscriber accounts (`tokens.example.txt`,
`subscribers.example.txt`) into the broker's folder. The commands of the clients and the accounts are in
[RUN-LAB4.md](../RUN-LAB4.md). The Python checks in `tests/` were written for the older runner and are not part of it.

## Layout

- `part1-http/broker` — HTTP broker (C#) on `HttpListener` (no web framework).
- `part1-http/go/publisher`, `part1-http/go/subscriber` — HTTP console clients (Go, standard library only).
- `part2-grpc/broker` — gRPC broker (C#, `Grpc.AspNetCore`).
- `part2-grpc/go/publisher`, `part2-grpc/go/subscriber` — gRPC console clients (Go, `google.golang.org/grpc`);
  `part2-grpc/go/pb` holds the generated code.
- `part2-grpc/proto/broker.proto` — shared contract.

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
tabs between the fields are accepted.

Where each broker looks for the file:

- Both brokers: `-tokens <path>`; default `tokens.txt` in the folder you start from (the
  `TOKENS_FILE` environment variable also works).
- The HTTP broker still accepts the older positional form: the address, then the tokens file, then the accounts file.

The optional subscriber accounts (see below) use a second file of the same kind, `subscribers.txt`:
`-subscribers <path>` (or the `SUBSCRIBERS_FILE` environment variable). A missing file only switches the accounts off.
The data folder is `-data <folder>` (or `BROKER_DATA`), default `broker-data`; the listen address is `-addr host:port`.

## The clients: the prompts of the publisher and the subscriber

Each client starts a prompt and accepts only `/register`, `/login`, `/help` and `/exit` until you are logged in.
`/register` makes an account, which has one role: a publisher account creates topics and publishes, a subscriber
account subscribes.

- Publisher: `/create_topic "topic" "password"`, `/authentificate_topic "topic" "password"`, `/publish "topic" "message"`,
  `/publish_focus "topic"` (every line typed is a message until `/exit`).
- Subscriber: `/subscribe "topic"`, `/unsubscribe "topic"`. The messages missed since the last one printed on a topic
  come first, at each login; the broker keeps that position.

The clients are `part*/go/publisher` and `part*/go/subscriber`; the prompt they share is `part*/go/internal/lab`.
All commands are in [RUN-LAB4.md](../RUN-LAB4.md).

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
- Limit: an unknown token is checked against every hashed line, about 70 ms per line (measured on the earlier Go broker; the C# broker uses the same iteration count). That is
  fine for a class of a few publishers; a production broker would store a public key id with each line.

### Subscriber accounts: the broker remembers what you missed (optional, beyond the assignment)

The older named form (a third argument, no longer in the Go clients) kept the position in a file on the subscriber's computer. A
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
- The broker's files hold the positions of the admin accounts (`broker-data/.positions/<account>.json`, the newest
  id it acknowledged per topic). The messages, the interactive accounts and their subscriptions are in `lab4.db`
  (see "Restart" below). The secret in `subscribers.txt` stays a hash.
- **Errors are said in words.** An unknown account token prints `Login refused: the broker does not know this
  account token (401)` (Unauthenticated over gRPC), says how to fix it with `broker admin subscribers add`, and the
  subscriber exits with code 1. A topic the account may not read prints `This account may not read topic=... (403)`
  once and is not tried again.
- `broker admin subscribers reset <name> <topic>` moves that topic's position to the newest message now.
  `reset <name>` without a topic forgets every position, so the next login starts from now.

### Managing publishers, accounts and topics: the admin commands (optional, beyond the assignment)

Both brokers (HTTP and gRPC) have an `admin` command that edits the tokens file and the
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

From the built program: `dist/<system>-<processor>/lab4-http-broker admin publishers list` (or `lab4-grpc-broker`);
from the source: `dotnet run --project part1-http/broker -- admin publishers list`. The two brokers print the same
text. The options may be written `-tokens` or `--tokens`; the defaults are `tokens.txt`, `subscribers.txt` and
`broker-data` in the current folder (`TOKENS_FILE`, `SUBSCRIBERS_FILE` and `BROKER_DATA` also work).

- `add` (when no token is given) and `rotate` make a random token (`tok-` or `sub-` and 32 hex digits) and print it once;
  `list` shows `hashed` for every stored secret (a plain-text token from an older file is shown masked).
- `*` in a publisher's topic list lets the publisher create topics that do not exist yet; see the next section.
- Names are 1–32 letters, digits, `_` or `-`; topic names the same (up to 64); a token is 8–128 characters
  without spaces. Duplicates, unknown names and revoking the last topic are errors with exit code 1.
- The files are changed line by line: comments and other lines stay as they are, line endings are kept, and the
  result is written through a temporary file. Stored messages are never touched.

## Part 1 — HTTP

Broker (C#; run from `part1-http/broker`, where the token file goes):

```powershell
cd part1-http/broker
copy ..\..\tokens.example.txt tokens.txt
dotnet run -- -addr 127.0.0.1:8080              # also: -data <folder> -tokens <file> -subscribers <file>
```

Subscriber and publisher (Go; run from `part1-http/go`, Go 1.24 or later):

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

- Input rules: a topic name is 1–64 letters, digits, `_` or `-` (anything else is 400, and a
  topic that is only subscribed to creates no folder); a publish needs a JSON body with a non-empty `body`
  (400 otherwise), at most 1 MiB (413); a wrong method on a known path is 405 with an `Allow` header.
  A publisher that is too slow sending its body gets 408 (30 seconds, `Connection: close`), and a broken connection never
  stops the broker. Ctrl+C stops the broker with a log line and exit code 0, and a port that is already in
  use ends it with a clear error and exit code 1.
- Publish saves the message, queues it and answers at once; a background delivery
  task queues it for every subscriber of the topic, in order, and each subscriber's own
  thread writes it out.
- A subscriber that disappears does not stop delivery to the others. It is removed when a
  write to it fails. A slow subscriber keeps its messages and does not hold up the others.
  The broker has no write timeout, so a subscriber that never reads again stays until its connection fails.
- Restart: each accepted message is written to `lab4.db` in the data folder (SQLite, write-ahead log, flushed
  before the answer) in a transaction that gives it the next id of its topic. A failed write answers 500 and
  nothing is stored. On start the broker reads the messages from the database and continues the ids. A topic
  that has no messages in the database yet gets the messages of its folder from before the database
  (`messages.json` and `messages.journal`), once. If one of those files cannot be read, the broker logs an error
  and refuses publishes to that topic (500 / `Internal`), and the file is not overwritten.
- The HTTP and the gRPC broker of one folder share `lab4.db`: a message written by one is delivered to the
  subscribers of the other within about 200 ms, and both see the same accounts, topics and subscriptions.
  The accounts that `accounts.json` held (from before the database) are imported once, when the database has none.
- Tokens: missing or unknown token → 401 + `WWW-Authenticate: Bearer`; a topic the token may not use → 403
  (see "Topic creation and ownership" for `*`).
  The sender is the token's owner; a `sender` field in the body is ignored.
- Default prefix is `http://localhost:8080/` so it runs without Administrator.
  To accept LAN connections on Windows, run once as Administrator:
  `powershell -ExecutionPolicy Bypass -File enable-lan-http.ps1` (adds the
  `HttpListener` URL ACL and the firewall rule), then start the broker with
  `http://+:8080/` (on Linux/Docker `http://+:8080/` works directly). `-addr 0.0.0.0:8080` is the same thing
  and, when Windows refuses the wildcard without the ACL, the broker says so and listens on `127.0.0.1` instead.

## Part 2 — gRPC

Broker (C#; run from `part2-grpc/broker`, where the token file goes):

```powershell
cd part2-grpc/broker
copy ..\..\tokens.example.txt tokens.txt
dotnet run -- -addr 127.0.0.1:5000        # also: -data <folder> -tokens <file> -subscribers <file>; dotnet run -- 5001 sets only the port
```

Subscriber and publisher (Go; run from `part2-grpc/go`, Go 1.26 or later; they take `host:port`, not a URL):

```powershell
cd part2-grpc/go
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

The project now has one broker (C#) and one set of clients (Go) for each protocol. The rounds below were run
on earlier layouts (a Go broker and C# clients also existed); the numbers of the current layout are in round 8.
Where a line speaks of "four brokers", "Go or C#" or "both brokers", read it as that history.

- Round 8 (the Windows PC; the single-implementation layout: C# brokers, Go publishers and subscribers): the guided
  demo passes **44 of 44** for both protocols with `run-lab4.ps1 demo both`, `tests/runner_smoke.py` passes
  48 of 48 on both startup scripts, and `tests/lab4_suite.py` passes **227 of 227** against the same programs
  (the admin CLI, HTTP input rules, two publishers into one topic, a stalled subscriber, accounts with real clients,
  topic creation and ownership, hashed secrets, `*` accounts, the shell commands, and the busy-port check). A second broker started on a port that is
  already in use now ends with an error without touching the stored messages (it binds the port before it loads them).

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

For a guided local test, use the [runner](../RUN-LAB4.md) and the steps in [LAB4-MANUAL-TEST.md](../LAB4-MANUAL-TEST.md):
`./run-lab4.sh broker` on the PC, then `subscriber` and `publisher` in two more windows (`.\run-lab4.cmd` on Windows).

