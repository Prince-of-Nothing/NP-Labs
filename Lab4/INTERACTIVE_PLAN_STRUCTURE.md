# Lab 4 Codebase Structure Document

> **Layout note.** This is an older plan. The project now has one implementation of each program: C# brokers and Go publishers/subscribers. The Go brokers and the C# clients named below were removed, and the builds are `lab4-<proto>-broker` (C#) and `lab4-<proto>-publisher|subscriber` (Go).


This document maps every file, API, token format, and entry point in `Lab4/` so other agents can work without collisions.

---

## 1. File Inventory

Every source file in `Lab4/` with a one-line purpose.

### Part 1 — HTTP (`Lab4/part1-http/`)

| File | Language | Purpose |
|------|----------|---------|
| `go/broker/main.go` | Go | HTTP broker: loads topics, handles `/topics`, `/topics/{topic}/messages`, `/stream`, `/ack`; journal + snapshot persistence; admin CLI |
| `go/broker/accounts.go` | Go | Subscriber account logic: token lookup, position store (`.positions/<account>.json`), `continueFrom` semantics |
| `go/broker/tokens.go` | Go | Token hashing (PBKDF2-SHA256), file parsing, identity derivation, credential caching |
| `go/broker/ownership.go` | Go | Topic creation/ownership: `owner.txt`, `accessTo` decision, `createTopic` race-safe |
| `go/broker/admin.go` | Go | Admin CLI: `publishers/subscribers list|add|remove|grant|revoke|rotate|hash`, `topics` scan, legacy migration |
| `go/publisher/main.go` | Go | Interactive HTTP publisher: reads stdin, sends `POST /topics/{topic}/messages` with Bearer token; `/login`, `/topic`, `/quit` commands |
| `go/subscriber/main.go` | Go | HTTP subscriber: `GET /topics/{topic}/stream`, optional `?after=` resume, multi-topic `*` follow, ACK on account |
| `go/subscriber/resume.go` | Go | Local state file `subscriber-<name>.state`: `broker <url>` + `topic id` lines, atomic rewrite |
| `broker/Program.cs` | C# | HTTP broker (HttpListener): same endpoints, same persistence, same admin CLI via `Accounts.cs` |
| `broker/Accounts.cs` | C# | Shared with gRPC broker: tokens/accounts parsing, PBKDF2 hashing, ownership, positions, admin CLI |
| `publisher/Program.cs` | C# | Interactive HTTP publisher (HttpClient): same commands as Go version |
| `subscriber/Program.cs` | C# | HTTP subscriber: same features, uses `ResumeState.cs` for local state |
| `subscriber/ResumeState.cs` | C# | Local state file `subscriber-<name>.state`: same format as Go |

### Part 2 — gRPC (`Lab4/part2-grpc/`)

| File | Language | Purpose |
|------|----------|---------|
| `proto/broker.proto` | Protobuf | Service definition: `Publish`, `Subscribe` (server-streaming), `ListTopics`, `Ack`; messages use `Timestamp` |
| `go/broker/main.go` | Go | gRPC broker: same core logic as HTTP broker, uses metadata `authorization: Bearer <token>` |
| `go/broker/accounts.go` | Go | **Identical to part1-http** (shared via copy) |
| `go/broker/tokens.go` | Go | **Identical to part1-http** |
| `go/broker/ownership.go` | Go | **Identical to part1-http** |
| `go/broker/admin.go` | Go | **Identical to part1-http** |
| `go/publisher/main.go` | Go | gRPC publisher: `GrpcChannel`, sends `Publish` with metadata, deadline 15s |
| `go/subscriber/main.go` | Go | gRPC subscriber: `Subscribe` stream, reads headers `last-id`, `account`, `resume-after`, ACKs |
| `go/subscriber/resume.go` | Go | **Identical to part1-http** |
| `go/pb/broker.pb.go` | Go | Generated protobuf messages |
| `go/pb/broker_grpc.pb.go` | Go | Generated gRPC client/server stubs |
| `broker/Program.cs` | C# | ASP.NET Core gRPC host (Kestrel HTTP/2), maps `BrokerService` |
| `broker/BrokerService.cs` | C# | gRPC service implementation: same logic as HTTP broker, uses `Channel<>` for delivery queue |
| `broker/Accounts.cs` | C# | **Identical to part1-http** (shared via copy) |
| `publisher/Program.cs` | C# | gRPC publisher: `GrpcChannel`, `Publish` with metadata, deadline |
| `subscriber/Program.cs` | C# | gRPC subscriber: `Subscribe` stream, headers, ACK, `ResumeState.cs` |
| `subscriber/ResumeState.cs` | C# | **Identical to part1-http** |

### Shared / Root

| File | Purpose |
|------|---------|
| `tokens.example.txt` | Sample tokens file (hashed), used by runners to seed `tokens.txt` |
| `tokens.txt` | Working tokens file (created by runners from example) |
| `run-lab4.ps1` | Windows/PowerShell runner: menu, demo, broker, subscribe, publish, admin, topic, check, build, stop, status |
| `run-lab4.sh` | Linux/macOS/Git Bash runner: same commands as `.ps1` |
| `run-lab4.exe` | Go launcher that invokes `run-lab4.ps1` (built from `tools/run-lab4-launcher/main.go`) |
| `scripts/build-all.ps1` | Builds all labs: `dotnet publish` for C#, `go build` for Go (Windows + Linux arm64), `cargo build` for Rust |
| `scripts/build-all.sh` | Same as `.ps1` for Unix |
| `tests/lab4_suite.py` | Python test suite: phases `admin`, `robust`, `multi`, `slow`, `accounts`, `create`, `hashing`, `labels` |
| `tests/coverage-cs/` | C# coverage test project for HTTP broker |
| `tools/run-lab4-launcher/main.go` | Source for `run-lab4.exe` |

---

## 2. Shared Account/Token Code (Collision Points)

These files are **duplicated** between `part1-http` and `part2-grpc` (same content, separate copies). Any change must be applied to both.

| File | Responsibility |
|------|----------------|
| `go/broker/tokens.go` | `hashSecret`, `secretMatches`, `storeToken`, `lookupFile`, `parseLines`, `identityOf`, `credCache` |
| `go/broker/accounts.go` | `lookupAccount`, `authAccount`, `posStore` (load/save/continueFrom/forget/move), `scanTopics` |
| `go/broker/ownership.go` | `accessTo`, `ownerOf`, `createTopic`, `loadOwner`, `writeFileAtomic` |
| `go/broker/admin.go` | Full admin CLI: `LineFile`, `Entry`, `adminList`, `adminAdd`, `adminRemove`, `adminTopics`, `adminRotate`, `adminHash`, `adminRewind`, `adminReset` |
| `broker/Accounts.cs` | **All of the above in C#**: `Secrets`, `CredLine`, `CredCache`, `CredFiles`, `Publishers`, `Accounts`, `Ownership`, `Positions`, `AdminCli` |

**Token file format** (`tokens.txt` / `subscribers.txt`):
```
<label>_pbkdf2-sha256$600000$<salt-base64>$<key-base64> <topic1,topic2,...>
```
- Legacy (still accepted): `<secret> <name> <topics>` or `<secret> <topics>`
- Publisher `"*"` in topic list → may create topics (ownership)
- Subscriber `"*"` → every topic
- Identity = `id-` + first 16 hex of SHA-256(`"lab4-identity\n" + stored-secret`)

**Position files**: `broker-data/.positions/<identity>.json` → `{ "topic": id, ... }`

---

## 3. Current Broker APIs

### HTTP Broker (part1-http) — `GET/POST /topics/...`

| Method | Path | Auth | Purpose |
|--------|------|------|---------|
| GET | `/topics` | — | List topics: `[{"topic":"grades","size":3}]` |
| POST | `/topics/{topic}/messages` | Bearer token (publisher) | Publish: body `{"sender":"x","body":"..."}` → `202 {id,topic,sender,body,time}` |
| GET | `/topics/{topic}/stream` | Optional Bearer (account) | Subscribe (NDJSON stream). Query: `?after=<id>&client=<name>` |
| POST | `/topics/{topic}/ack` | Bearer token (account) | Ack: body `{"id":N}` → `204` |
| — | `/accounts/...` | Bearer (account) | **Opt-in** via `-open-registration` (not in current code) |

**Response headers on Subscribe**:
- `X-Last-Id`: newest message id at subscription time
- `X-Account`: account identity (when account token used)
- `X-Resume-After`: position used for replay

### gRPC Broker (part2-grpc) — `broker.Broker`

| RPC | Request | Response | Auth (metadata) |
|-----|---------|----------|-----------------|
| `Publish` | `PublishRequest{topic,sender,body}` | `PublishReply{id,topic,sender,body,time}` | `authorization: Bearer <token>` |
| `Subscribe` | `SubscribeRequest{topic,client,after_id?}` | `stream Message{id,topic,sender,body,time}` | `authorization: Bearer <token>` (account) |
| `ListTopics` | `ListTopicsRequest{}` | `ListTopicsReply{topics[]}` | — |
| `Ack` | `AckRequest{topic,id}` | `AckReply{}` | `authorization: Bearer <token>` (account) |

**Response headers on Subscribe** (metadata):
- `last-id`: newest id at subscription time
- `account`: account identity (when account token used)
- `resume-after`: position used for replay

---

## 4. Token File Formats

### `tokens.example.txt` (sample, hashed)
```text
# Publisher tokens: one line per publisher, <label>_<hash> <topic1,topic2>
teacher_pbkdf2-sha256$600000$BdMTJM+b+W88EDw1Emq/Sw==$sPRjhkBnyAx/U9EkczF9wxwwe3ldRV4+PX6cm7AJXKs= grades,news
phone_pbkdf2-sha256$600000$i+a5Ulpsq3QeXUACc2j4tw==$yBHXsW2hdOaFSp9vvvvxvzlEw17IG37kBmFlRzEaL80= grades
```

### `tokens.txt` (working, created by runners from example)
Same format. Created on first run; **never overwritten**. Broker re-reads on every publish.

### `subscribers.txt` (accounts, created by `broker admin subscribers add`)
```text
<label>_pbkdf2-sha256$600000$<salt>$<key> <topic1,topic2|*>
```
- `"*"` → all topics
- No name in file; identity derived from secret

---

## 5. Client Entry Points

### Publisher (both protocols)
```
publisher <brokerUrl> <topic> <sender> [token]
```
- Reads lines from stdin; `/login <token>`, `/topic <name>`, `/quit`
- `//text` sends a line starting with `/`

### Subscriber (both protocols)
```
subscriber <brokerUrl> <topic>[,<topic>...|*] [name] [token]
```
- `name` → local state file `subscriber-<name>.state` (resume across restarts)
- `token` (account) → broker keeps position (no state file needed); `name` may be `-` (none)
- `*` as topic → follows all broker topics, polls `/topics` every 2s

### Flags (broker)
| Flag | Default | Description |
|------|---------|-------------|
| `-addr` | `:8080` (HTTP) / `:5000` (gRPC) | Listen address |
| `-data` | `broker-data` | Data directory |
| `-tokens` | `tokens.txt` | Publisher tokens file |
| `-subscribers` | `subscribers.txt` | Subscriber accounts file (optional) |

---

## 6. Existing `-reconnect` Logic

**No `lab4-reconnect-wip` folder exists** in the repository.

The reconnect/resume logic is built into the subscribers:
- **Named subscriber** (`name` arg): local file `subscriber-<name>.state` stores `broker <url>` + `topic lastId`. On restart, sends `?after=<lastId>`.
- **Account subscriber** (`token` arg): broker stores position in `.positions/<identity>.json` via `ACK`. On reconnect, broker sends missed messages first (headers `account`, `resume-after`).
- **gRPC subscriber**: same, uses `after_id` in `SubscribeRequest` or account token in metadata.

No separate "reconnect" module or shared folder.

---

## 7. Test Suite — `tests/lab4_suite.py`

Run: `python tests/lab4_suite.py [phase ...]` (default: all phases)

| Phase | Description |
|-------|-------------|
| `admin` | Admin CLI: add/grant/revoke/rotate/remove/hash for publishers & subscribers; legacy format migration; CRLF/comment preservation; cross-language output match |
| `robust` | HTTP input robustness: empty body, blank body, invalid JSON, missing token, unknown token, wrong topic (403), oversize (413), wrong method (405), bad topic name, aborted connections, slow body (408 after 30s), port conflict, SIGINT shutdown |
| `multi` | Two publishers → one topic (HTTP & gRPC): 30 messages each, verify all 60 delivered in order, journal ids 1..60 no gaps |
| `slow` | Stalled subscriber: one subscriber `SIGSTOP`ped while 300×30KB messages published; other subscriber must get all 300 |
| `accounts` | Matrix: every broker/client pair (Go/CS × HTTP/gRPC) with account token: publish while away, resume catches up, ACK persists position, broker restart keeps position |
| `create` | Topic creation & ownership: `*` publisher creates topic, owns it; listed publisher creates topic (no owner); race for same name; rotate moves ownership; restart preserves |
| `hashing` | Cross-language hash compatibility: file written by other language's admin works; plain-text legacy tokens accepted; `hash` converts them; malformed hash line doesn't block others |
| `labels` | Token labels (`grades_`, `any_`, `news_`): add prints labelled token; stored line keeps label; rotate preserves label; plain labelled line works pre-hash; hash keeps label |

**Environment variables**:
- `LAB4_BIN` — Go binaries folder (default: `dist/<os>-<arch>`)
- `LAB4_ROOT` — Lab4 folder
- `LAB4_RUNS` — Scratch folder (default: system temp)

---

## 8. Runner Menus

### `run-lab4.ps1` (Windows/PowerShell)

```
1) Guided HTTP demo (all tasks, several topics, resume)
2) Guided gRPC demo (all tasks, several topics, resume)
3) Guided both demos
4) Start HTTP broker (foreground)
5) Start gRPC broker (foreground)
6) Start a subscriber (one or more topics, optional name)
7) Start a publisher
8) Check setup
9) Stop Lab 4 processes
10) Show status
11) New topic, with its publisher, token and user
0) Exit
```

**Direct commands**:
- `run-lab4.ps1 demo [http|grpc|both]`
- `run-lab4.ps1 broker [http|grpc] [addr]`
- `run-lab4.ps1 admin <http|grpc> <group> <command> [args]`
- `run-lab4.ps1 topic [http|grpc]`
- `run-lab4.ps1 subscribe <http|grpc> <broker-url> [topics] [name] [token]`
- `run-lab4.ps1 publish <http|grpc> <broker-url> [topic] [sender] [token]`
- `run-lab4.ps1 check|build|stop|status`

### `run-lab4.sh` (Linux/macOS/Git Bash)

Same menu (option 10 = Pinggy tunnel, 11 = status, 12 = new topic).

Same direct commands.

---

## 9. Build Scripts

### `scripts/build-all.ps1` / `scripts/build-all.sh`

**Output**: `dist/win-x64/`, `dist/linux-arm64/`, `dist/logs/`

**C#** (`dotnet publish -c Release`):
```
Lab4/part1-http/broker/Broker.csproj        → lab4-http-broker-cs/
Lab4/part1-http/publisher/Publisher.csproj  → lab4-http-publisher-cs/
Lab4/part1-http/subscriber/Subscriber.csproj → lab4-http-subscriber-cs/
Lab4/part2-grpc/broker/Broker.csproj        → lab4-grpc-broker-cs/
Lab4/part2-grpc/publisher/Publisher.csproj  → lab4-grpc-publisher-cs/
Lab4/part2-grpc/subscriber/Subscriber.csproj → lab4-grpc-subscriber-cs/
```

**Go** (`CGO_ENABLED=0 go build`):
| Target | Source Dir | Output Name |
|--------|------------|-------------|
| `./broker` | `Lab4/part1-http/go` | `lab4-http-broker-go` |
| `./publisher` | `Lab4/part1-http/go` | `lab4-http-publisher-go` |
| `./subscriber` | `Lab4/part1-http/go` | `lab4-http-subscriber-go` |
| `./broker` | `Lab4/part2-grpc/go` | `lab4-grpc-broker-go` |
| `./publisher` | `Lab4/part2-grpc/go` | `lab4-grpc-publisher-go` |
| `./subscriber` | `Lab4/part2-grpc/go` | `lab4-grpc-subscriber-go` |

Built for **Windows amd64** and **Linux arm64** (and host OS/arch on Unix).

**Rust** (optional, Lab 2 only): `cargo build --release`

**Launcher**: `tools/run-lab4-launcher/main.go` → `run-lab4.exe` (Windows only)

**Checksums**: `dist/SHA256SUMS.txt`

---

## Key Collision Warnings

1. **`Accounts.cs` / `tokens.go` / `accounts.go` / `ownership.go` / `admin.go`** are **copied** between `part1-http` and `part2-grpc`. Any fix must be applied to both.
2. **`ResumeState.cs` / `resume.go`** are copied between HTTP and gRPC subscribers.
3. **Runner scripts** create `tokens.txt` from `tokens.example.txt` on first run — **never overwrite** an existing file.
4. **Admin CLI** edits the same files the broker reads (`tokens.txt`, `subscribers.txt`, `.positions/`) — works while broker runs.
5. **Port defaults**: HTTP 8080 / gRPC 5000 (demo uses 18080 / 15000).

---

*Generated by exploration of `Lab4/` — no code modified.*