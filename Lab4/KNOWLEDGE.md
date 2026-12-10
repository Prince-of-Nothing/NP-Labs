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
| `POST /topics/{topic}/ack` | 204; optional extension for subscriber accounts (see below), not part of the lab's table |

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
- The proto has one extra optional rpc after the lab's contract, `Ack` (used only by subscriber accounts).
  `Publish`, `Subscribe` and `ListTopics` and the `Message` fields 1-5 are exactly the given ones.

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
`broker-data/.positions/<account>.json` (temp file, fsync, rename; positions only move forward). On the next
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
a person who can run the command on the broker's machine can already edit the files. Tokens are shown masked
(8 characters) unless `--full` is given.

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

## Robustness (round 5)

Checked against the lab's "errors are logged, the broker never crashes": malformed or missing bodies are 400
(a non-empty `body` is required), more than 1 MiB is 413, a wrong method is 405 with `Allow`, bad topic names are
400 and never create a folder, a closed or aborted connection is logged and ignored (the C# HTTP broker used to
die on one of those: an unhandled `NullReferenceException` in `HttpListener` when it read the client address of a
connection that was already gone; fixed and tested with 800 aborted connections), Ctrl+C stops a broker with a
log line and exit code 0, a port already in use ends it with an error line and exit code 1. All writes of
snapshots, the journal and positions are flushed to disk. The Go HTTP broker also times out a publisher that is
too slow sending its body (408) without limiting the open subscriber streams.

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
  line when the content changes. Go and C# brokers were both tested after this change (C# on Linux, .NET 10.0.115, not on Windows).
- Subscribers take `topic` or `topic1,topic2`: one stream per topic, output `[topic] sender: body`. An optional third argument (a name) turns on the catch-up described above; an optional fourth (an account token) uses the broker-side position instead (`-` as the name means none).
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
