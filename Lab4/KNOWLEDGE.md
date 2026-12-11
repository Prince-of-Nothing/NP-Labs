# Lab 4 — Message Broker: implementation notes and defense answers

## What is implemented

Two independent implementations of the same broker:

- **Part 1 HTTP** (`part1-http/`, C# with `HttpListener`, Go with `net/http`).
- **Part 2 gRPC** (`part2-grpc/`, C# with `Grpc.AspNetCore`, Go with
  `google.golang.org/grpc`), one shared `proto/broker.proto`.

Publishers and subscribers know only the broker. Every topic keeps its messages
in order; ids start at 1 and grow by one. Publish saves and queues the message,
then returns at once; a background delivery task writes to every subscriber of the
topic.

## HTTP API (Part 1)

| Request | Result |
|---|---|
| `POST /topics/{topic}/messages` | 202 Accepted + message (`id`, `topic`, `sender`, `body`, `time`) |
| `GET /topics/{topic}/stream` | 200 OK, open response, one JSON message per line |
| `GET /topics` | 200 OK, topics + sizes |

- Tokens file lines: `<token> <publisher> <topic1,topic2>`.
- Missing/unknown token → 401 + `WWW-Authenticate: Bearer`; wrong topic → 403.
- Persistence: `broker-data/<topic>/messages.journal` gets one line per accepted message,
  flushed before the answer; `messages.json` is a snapshot rewritten through `.tmp` and renamed
  every 100 messages; ids resume from max(id)+1 after replaying the journal.

## gRPC contract (Part 2)

```proto
service Broker {
  rpc Publish (PublishRequest) returns (PublishReply);
  rpc Subscribe (SubscribeRequest) returns (stream Message);
  rpc ListTopics (ListTopicsRequest) returns (ListTopicsReply);
}
```

- Publish unary, Subscribe server-streaming, ListTopics unary.
- Same topics/messages/ids/persistence as Part 1; no HTTP API in this part.
- Token in `authorization` metadata (`Bearer <token>`); missing/unknown →
  `Unauthenticated`, topic not allowed → `PermissionDenied`.

## Verified

- Two publishers, one topic: 20 messages, ids 1–20 unique, all delivered, no loss.
- Two subscribers: both receive every message, in order.
- Subscriber gone: removed, delivery to the others continues.
- Restart: stored messages still there, next id continues (1,2 → restart → 3).
- HTTP auth 401/403/202; gRPC Unauthenticated/PermissionDenied/OK.
- Go and C# interoperate: Go publisher/subscriber against the C# broker and
  C# publisher/subscriber against the Go broker; `ListTopics` returns sizes on
  both brokers.

## Why these choices

**Why 202 Accepted and not 200?** The request is accepted and queued; delivery to
subscribers happens later in the background. 202 says "accepted for processing",
not "already delivered to everyone".

**Why a queue plus a background delivery task?** It decouples publisher latency
from subscriber speed. A slow subscriber must not block a publish, unless the Go
queue (1024 messages) is full. The queue keeps
per-topic order; one delivery task consumes messages in order and fans them out.

**How are ids unique with two publishers at the same time?** Each topic has a
lock; `NextId++`, append and timestamp happen inside it. Two publishers therefore
get consecutive, unique ids. The topic map has its own lock because new topics
can be created concurrently.

**How does one publish reach several subscribers?** The delivery task keeps a
list of open subscribers per topic, snapshots it, and appends the message to each
subscriber's own queue. Appending never waits, so the delivery task never waits for a
client. Each subscriber's handler writes its queue out in order. A failed write removes
that subscriber; the others continue.

**How is a gone subscriber detected?** HTTP: the heartbeat write (sent every 5 seconds
when there is no message) or a message write fails, so the subscriber is marked dead and
removed. The Go HTTP broker also has a 30-second write deadline. gRPC: the request's
context is cancelled, or a send fails, and the Subscribe handler returns and removes the
stream. The Go gRPC broker's keepalive pings close a dead connection, which fails the send.

**How does a restart lose nothing?** Every accepted message is appended to the topic's
journal and flushed to disk before the publish is answered. Every 100 messages the whole topic
is written to a temporary file and renamed over `messages.json`, and the journal is emptied.
On startup the broker loads `messages.json`, replays the journal lines it does not hold yet, and
sets `NextId = max(id)+1`, so old messages and id continuity survive a kill. A line cut short by
the crash is dropped. A crash during a snapshot leaves the old file intact, because the
replacement is a rename.

**Why is the broker not an existing broker?** The lab requires the broker itself:
only the standard HTTP server/client (Part 1) and gRPC (Part 2); RabbitMQ, Kafka,
Redis, NATS, etc. are forbidden.

**What is logged?** Every request (method, path, client), every publish (id,
topic, sender, client), every delivery (id, topic) and subscriber add/remove,
with the result.

**HTTP vs gRPC.** HTTP/1.1 with JSON and hand-written paths/status codes versus a
typed `.proto` contract, generated stubs, binary protobuf over HTTP/2 and a
server-streaming call. The gRPC version has no HTTP API; the contract replaces
the table of methods and fields.

<<<<<<< Updated upstream
**Do subscribers get old messages after reconnect?** No. `Subscribe` delivers new
messages as they arrive, as the lab requires. Persistence is for surviving a
broker restart and continuing ids, not for replaying history to a new subscriber.
=======
**Do subscribers get old messages after reconnect?** Not by default. A plain `Subscribe`
delivers messages published after it subscribed, as the lab requires, and a restart does not
change that. Persistence is for surviving a broker restart and continuing ids. A subscriber that
is started with a **name** is the one exception: it saves the id of the last message it printed
for each topic (`subscriber-<name>.state`) and sends it as `after` (HTTP `?after=<id>`) or
`after_id` (gRPC) on the next start. The broker then sends the messages with a higher id first
and the live ones after them. Subscribing and taking the replay happen under the topic lock, so
there is no gap or duplicate. This goes beyond the assignment; the plain behaviour is the default
and the one to describe first.

**Can several publishers write to one topic, and one subscriber receive all of them?** Yes, and the
sender is the owner of each publisher's own token. Two publishers with different tokens wrote 30 messages
each into one topic at the same time: the subscriber got all 60, each publisher's messages in order, and the
ids on disk were 1..72 without a gap or a duplicate (Go and C# brokers, HTTP and gRPC). The per-topic lock
is what keeps the ids unique and the order the same for every subscriber.

**A subscriber that is only a session has no state file. What then?** (optional, beyond the assignment)
A **subscriber account** is a line `<token> <account> <topics>` in `subscribers.txt`. The subscriber sends the
account token (`Authorization: Bearer` / `authorization` metadata) and acknowledges each message after printing it
(`POST /topics/<t>/ack` or the `Ack` rpc). The broker keeps the last acknowledged id per account and topic in
`broker-data/.positions/<id>.json`, `<id>` being the account's id derived from its secret (temp file, fsync, rename; positions only move forward). On the next
subscribe the broker sends everything after that id first and then the live messages, under the topic lock, so
there is no gap or duplicate. The archive is the topic history the broker already stores, so nothing is stored twice.
It is at least once: a crash between printing and acknowledging repeats one message, never loses one. The first
start of an account follows from the newest id. An account token only reads; it cannot publish.
The default is unchanged: a subscriber without a token gets only what is published after it subscribes.

**How are publisher keys and subscriber accounts managed?** (optional, beyond the assignment) By the `admin`
command of each broker: `publishers list|add|remove|grant|revoke|rotate`, `subscribers` the same plus
`rewind|reset`, and `topics`. It edits `tokens.txt` and `subscribers.txt` (and the positions) on the server, line by
line, keeping comments and line endings, and the running broker reads the files at every use, so there is no
restart. It is deliberately not a network API: the HTTP table and the gRPC contract of the lab stay as they are, and
a person who can run the command on the broker's machine can already edit the files. Tokens are stored as hashes, so `list` shows
`hashed`; a new token is shown once, when it is made.
>>>>>>> Stashed changes

**Slow subscriber.** Each subscriber has its own queue. Delivery only appends to the
queues, so it never waits for a client, and one slow client cannot hold up the others.
A subscriber is removed when it can no longer receive: a write to it fails (the client
has gone or the connection is dead). The Go HTTP broker also removes one whose write stalls
for 30 seconds. The Go gRPC broker sends keepalive pings, which close a dead connection.
A subscriber that is slow but alive keeps its messages. It is not dropped because its queue
is long. The C# brokers have no write timeout, so a subscriber that stops reading and never
resumes stays connected until its connection fails.

**Token errors.** HTTP uses 401 for "no/unknown token" and 403 for "valid token,
topic not allowed". gRPC uses `Unauthenticated` and `PermissionDenied` for the
same two cases.

<<<<<<< Updated upstream
=======
**How are the tokens stored, and why?** (round 6, beyond the assignment) A token is a secret that the client sends;
the broker only has to recognise it. So the file keeps a PBKDF2-HMAC-SHA256 hash of it: `pbkdf2-sha256$600000$<salt>$<key>`,
with a random 16-byte salt per line and 600 000 iterations (the OWASP 2023 figure). If the file is read by someone else,
each guess costs 600 000 iterations. The admin commands print a new token once and store only its hash. The broker derives
the key again from the presented token with the line's salt and iteration count, and compares the two keys in constant
time (`subtle.ConstantTimeCompare` in Go, `CryptographicOperations.FixedTimeEquals` in C#). Both brokers use the same format,
so a file written by either language's admin is read by the other; the suite checks both directions.

**Why PBKDF2 and not SHA-256, bcrypt or argon2?** A fast hash such as plain SHA-256 can be tried with billions of guesses
a second, which is only acceptable for random tokens of 128 bits, and the lab's sample tokens are short and readable. PBKDF2
is in the standard library of both languages (Go `crypto/pbkdf2`, since Go 1.24, and .NET `Rfc2898DeriveBytes.Pbkdf2`).
bcrypt and argon2 are not in either standard library, so the two brokers would need a third-party package each.

**What does a publish cost?** One derivation per hashed line that is checked: about 70 ms per line on the Go broker here.
The first publish with a token, for one version of the file, pays that; the broker then remembers the match in memory,
keyed by the SHA-256 of the presented token, until the file changes. An **unknown** token is checked against every hashed
line on every request. That is the honest limit of this design: a client can make the broker spend about 70 ms per line
per request. A production broker would store a public key id with each line, so one line is checked per request.

**Do a rotation or a removal take effect at once?** Yes. The file is read at every publish, and the memory of verified
tokens is emptied as soon as the file changes, so the old token gets 401 at its next publish (the suite checks it).

**Why does `*` let a publisher create topics, and who owns them?** The assignment names topics in the publisher's line. Without
`*` nothing changes: a publisher can use the topics it lists, and a listed topic is created by its first message, with no
owner. A line with `*` lets its publisher create any new topic name. The publisher that creates it becomes the owner: the
owner is written to `broker-data/<topic>/owner.txt`, so the right survives a restart. It is the publisher's id, derived from the
stored secret, not the token and not a name: the lines hold no name. `rotate` moves the ownership to the new id (see the admin
commands in the README), so the owner keeps the topic through a rotation. Ownership gives the right to publish to that one topic and nothing else; for a topic that
already exists, the token must be listed for it or be its owner. Two creators racing for one new name are serialized by a
lock in the broker: one creates it and the other gets 403 (the suite checks it). The admin decides who may create topics
(only the lines with `*`), which is the reading we chose for "may create"; a token holder cannot create topics by itself.

**What did the 408 need on the C# broker?** `HttpListener` gives no deadline for reading a request body. The body is now
read on a worker task, and if it is not complete within 30 seconds the broker answers 408 with `Connection: close`; the
worker ends when the connection closes. Tested with a socket that sends the headers and then stops: the 408 arrives after
30 seconds, and the next publish is accepted.

**How do the runners work on Linux, macOS and Windows?** One script for each system, the same commands: `run-lab4.sh` and
`run-lab4.ps1` (started by `run-lab4.cmd`, which sets the execution policy for that one run). Each script finds its own
folder, builds the six Go programs for the computer into `dist/<system>-<processor>` (`linux-amd64`, `linux-arm64`,
`darwin-arm64`, `windows-amd64`, ...), copies the sample tokens and accounts into its work folder on the first run, and never
overwrites a file that exists. The demo writes its own tokens and stores them as hashes with `publishers hash`. Nothing is
installed; Go is the one requirement.

**How does a `*` subscriber follow topics created later, and what does it get after a restart?** (round 7, beyond the
assignment) The account is the login. Its line says `*`, so every topic is allowed. The client reads the topic list
(`GET /topics`, or `ListTopics` over gRPC) every two seconds and starts a follower for each topic it has not seen; a topic
created later is followed live. When the subscriber is closed and started again, it logs in on each topic with the same
token, and the broker sends what the account missed on that topic, in order, once. The rule that makes this right is in the
position file: the first login of an account (no `.positions` file for its id yet) starts every topic that exists at that moment from
its newest message, so a new account does not get the old history, as before. A topic that appears later has no position
for that account, so it is read from its first message (id 0): the account was not there when it was created and missed all of
it. A topic the admin grants later and that already has messages is read from the start for the same reason; the README says so.

**Why is `reset` different now?** Before round 7, `reset <name> <topic>` deleted the topic's position, and the next login
would then start that topic from its newest message. Under the new rule a missing position means "read from the start", so
`reset <topic>` now moves the position to the newest message at that moment. `reset <name>` without a topic still forgets every
position, which makes the next login a first login (from now). The suite checks both.

**What does a refused account token look like to the subscriber?** The broker answers 401 (Unauthenticated over gRPC) and the
subscriber prints `Login refused: the broker does not know this account token`, says how to fix it, and exits with code 1. A
topic the account may not read answers 403 (PermissionDenied): the subscriber prints it once and does not try again. Over gRPC a
refused stream sends no headers, so the refusal is read on the first receive; the clients check both places (the Go gRPC client
had a bug here, found by the suite, and is fixed).

**How do we know the files stay right?** The live walkthrough and the suite check the position file after each login (the
newest acknowledged id per topic), the message log (`messages.journal` and `messages.json`: ids 1..n with no gap) and that
`subscribers.txt` still holds hashes and no plain-text secret. Both HTTP and gRPC, Go and C#.

**How is the code covered?** Go: the whole suite was run against binaries built with `go build -cover`; the coverage counts
the broker, admin and client code. C#: the broker assemblies are driven in process by two xunit tests (`Lab4/tests/coverage-cs`)
that start each broker's entry point and call it over HTTP or gRPC, measured with the Microsoft code coverage collector. The
numbers are in `Lab4/evidence/round-7-live-test/coverage-summary.md`. The C# suite runs the brokers as separate processes, so
its coverage is the in-process test's, not the suite's.

## Robustness (round 5)

Checked against the lab's "errors are logged, the broker never crashes": malformed or missing bodies are 400
(a non-empty `body` is required), more than 1 MiB is 413, a wrong method is 405 with `Allow`, bad topic names are
400 and never create a folder, a closed or aborted connection is logged and ignored (the C# HTTP broker used to
die on one of those: an unhandled `NullReferenceException` in `HttpListener` when it read the client address of a
connection that was already gone; fixed and tested with 800 aborted connections), Ctrl+C stops a broker with a
log line and exit code 0, a port already in use ends it with an error line and exit code 1. All writes of
snapshots, the journal and positions are flushed to disk. Both HTTP brokers time out a publisher that is too slow
sending its body: 408 after 30 seconds, with `Connection: close`, and the open subscriber streams are not limited.
The C# broker reads the body on a worker task with that deadline.

>>>>>>> Stashed changes
## Layout

- `part1-http/broker`, `part1-http/publisher`, `part1-http/subscriber`
- `part1-http/go/{broker,publisher,subscriber}`
- `part2-grpc/broker`, `part2-grpc/publisher`, `part2-grpc/subscriber`
- `part2-grpc/go/{broker,publisher,subscriber}`, `part2-grpc/go/pb` (generated)
- `part2-grpc/proto/broker.proto` (shared contract)

## Cross-device notes (2026-11-26)

- `tokens.txt` is read again on every publish, so edits apply at once. It may be UTF-8 with
  or without a BOM, or UTF-16 (Windows PowerShell 5 `>`); the Go brokers decode both. A read
  error (file missing in the folder the broker started from, a lock, a folder with that name)
  refuses every publish and is logged once. Each broker logs the full path at startup and a
  line when the content changes. The C# brokers got the same change but were not compiled.
- Subscribers take `topic` or `topic1,topic2`: one stream per topic, output `[topic] sender: body`.
- A token is always required: with no `tokens.txt`, every publish gets 401. The
  broker records the **token owner** as the sender,
  not a client-supplied name; topic names are validated so they cannot escape
  the `broker-data` directory.
- Cross-device evidence: HTTP (Go broker on the desktop, Go phone + C# desktop
  clients) and gRPC (C# broker, Go phone + C# desktop clients), 2 publishers and
  2 subscribers, auth and restart checks:
  [evidence/cross-device-2026-11-26/](./evidence/cross-device-2026-11-26/README.md).
- On Windows, run `enable-lan-http.ps1` once as Administrator to allow the C#
  `HttpListener` broker on `http://+:8080/`.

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
