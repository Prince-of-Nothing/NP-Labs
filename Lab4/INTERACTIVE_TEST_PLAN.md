# Lab 4 Interactive Features Test Plan

> **Layout note.** This is an older plan. The project now has one implementation of each program: C# brokers and Go publishers/subscribers. The Go brokers and the C# clients named below were removed, and the builds are `lab4-<proto>-broker` (C#) and `lab4-<proto>-publisher|subscriber` (Go).


## New Test Phase: "Interactive Accounts & Topics"

This document describes the test suite extension for Lab 4's **new interactive features** (to be implemented). The tests cover self-service account registration, login, subscription management, and publisher topic entry — all exposed as HTTP/JSON endpoints on the broker (opt-in via `-open-registration`).

**Status**: These features are **not yet implemented** in any of the 4 brokers. This test plan defines the expected behavior for the implementation.

All tests run on **all 4 brokers**: Go HTTP, Go gRPC, C# HTTP, C# gRPC.

---

## Test Infrastructure

### Existing Patterns to Follow

The test suite (`tests/lab4_suite.py`) uses these conventions:

- **`fresh_dir(...)`** — creates an isolated scratch directory under `LAB4_RUNS`
- **`start_broker(kind, proto, wd, port)`** — starts a broker, returns the process
- **`start_client(lang, role, proto, args, out_path)`** — starts a subscriber/publisher CLI
- **`publish_cli(lang, proto, url, topic, sender, tok, lines)`** — sends messages via publisher CLI
- **`wait_lines(path, n, prefix, timeout)`** — polls a subscriber output file for N lines
- **`check(group, name, ok, detail)`** — records a PASS/FAIL with optional detail
- **`admin(kind, proto, wd, *args)`** — runs broker admin CLI commands
- **`add_entry(kind, proto, wd, group, name, *args)`** — adds publisher/subscriber via admin
- **`ident(wd, name)`** — returns the broker's identity (id-...) for a test label

### Broker Matrix (from build scripts)

| Kind | Proto | Broker Binary | Publisher | Subscriber |
|------|-------|---------------|-----------|------------|
| go   | http  | `lab4-http-broker-go` | `lab4-http-publisher-go` | `lab4-http-subscriber-go` |
| go   | grpc  | `lab4-grpc-broker-go` | `lab4-grpc-publisher-go` | `lab4-grpc-subscriber-go` |
| cs   | http  | `lab4-http-broker-cs` | `lab4-http-publisher-cs` | `lab4-http-subscriber-cs` |
| cs   | grpc  | `lab4-grpc-broker-cs` | `lab4-grpc-publisher-cs` | `lab4-grpc-subscriber-cs` |

Built output locations (from `scripts/build-all.*`):
- Go: `dist/<os>-<arch>/`
- C#: `dist/<os>-<arch>/lab4-<proto>-<role>-cs/`

### Common Setup for Interactive Tests

Each test creates a broker with `-open-registration` and a data directory:

```python
def start_interactive_broker(kind, proto, wd, port):
    if kind == "go":
        bin_name = f"lab4-{proto}-broker-go"
        args = [f"{BIN}/{bin_name}", "-addr", f"127.0.0.1:{port}", "-open-registration"]
    else:
        bin_name = f"lab4-{proto}-broker-cs"
        if proto == "http":
            args = [f"{BIN}/{bin_name}", f"http://127.0.0.1:{port}/", "-open-registration"]
        else:
            args = [f"{BIN}/{bin_name}", str(port), "-open-registration"]
    # ... same as start_broker but with -open-registration
```

**Note**: The C# brokers are self-contained executables after `dotnet publish`, not `dotnet dll` invocations.

---

## Token & Identity Formats (Reference)

From the shared account/token code (`tokens.go`, `Accounts.cs`):

**Token file format** (`tokens.txt` / `subscribers.txt`):
```
<label>_pbkdf2-sha256$600000$<salt-base64>$<key-base64> <topic1,topic2,...>
```
- Legacy (still accepted): `<secret> <name> <topics>` or `<secret> <topics>`
- Publisher `"*"` in topic list → may create topics (ownership)
- Subscriber `"*"` → every topic
- Identity = `id-` + first 16 hex of SHA-256(`"lab4-identity\n" + stored-secret`)

**Position files**: `broker-data/.positions/<identity>.json` → `{ "topic": id, ... }`

**Interactive state files** (to be created by implementation):
- `broker-data/.positions/subscriptions_<identity>.txt` — active subscriber subscriptions (one topic per line)
- `broker-data/.positions/entered_<identity>.txt` — active publisher entered topics (one topic per line)

---

## Test Cases

### 1. Register — Subscriber & Publisher Self-Registration

**Endpoints:** `POST /accounts/subscribers`, `POST /accounts/publishers`

**Setup:**
- Start broker with `-open-registration` on a fresh directory
- No pre-existing `tokens.txt` or `subscribers.txt`

**Steps:**
1. POST `/accounts/subscribers` with `{"password": "alice123", "topics": "grades,news"}`
2. Verify response: 201, JSON with `token` (format `label_password`) and `identity` (`id-...`)
3. Check `subscribers.txt` contains a line: `<label>_pbkdf2-sha256$600000$... grades,news`
4. POST `/accounts/publishers` with `{"password": "teacher123", "topics": "grades,*"}`
5. Verify response: 201, token format `label_password` (label is first topic, or `any` for `*`)
6. Check `tokens.txt` contains a line: `<label>_pbkdf2-sha256$600000$... grades,*`

**Expected Result:**
- Token returned in response (shown once, never stored in plaintext)
- File line has format `<label>_<hash> <topics>`
- Hash is PBKDF2-SHA256 with 600000 iterations (matches `Secrets.Hash` / `hashSecret`)
- Label derived from first topic, or `sub`/`pub`/`any`/`all` per `defaultLabel` logic
- Identity matches `Secrets.IdentityOf(stored)` / `identityOf(stored)`

**Cleanup:** Stop broker, remove scratch directory.

---

### 2. Login — Valid & Invalid Token

**Endpoint:** `POST /accounts/login`

**Setup:**
- Register a subscriber and a publisher as in Test 1
- Capture returned tokens

**Steps:**
1. POST `/accounts/login` with `{"token": "<valid subscriber token>"}`
   - Expect 200, JSON: `{"type": "subscriber", "identity": "id-...", "topics": "grades,news"}`
2. POST `/accounts/login` with `{"token": "<valid publisher token>"}`
   - Expect 200, JSON: `{"type": "publisher", "identity": "id-...", "topics": "grades,*", "canCreate": true}`
3. POST `/accounts/login` with `{"token": "invalid_token"}`
   - Expect 401 with `WWW-Authenticate: Bearer`
4. POST `/accounts/login` with `{"token": ""}` or missing token
   - Expect 400

**Expected Result:**
- Valid tokens return account info with correct type, identity, topics
- Invalid/unknown tokens return 401
- Malformed requests return 400
- Publisher response includes `canCreate` boolean for `*` in topic list

**Cleanup:** Stop broker.

---

### 3. Rate Limiting — Rapid Register Requests

**Endpoints:** `POST /accounts/subscribers`, `POST /accounts/publishers`

**Setup:**
- Start broker with `-open-registration`
- Rate limiter: 5 req/s burst, 1 req/s sustained (Go: `rate.NewLimiter(rate.Every(time.Second), 5)`)

**Steps:**
1. Send 10 rapid POST `/accounts/subscribers` requests with different passwords
2. Count responses: first ~5 should be 201, subsequent should be 429 with `Retry-After: 1`
3. Wait 2 seconds, send another request — should succeed (201)
4. Repeat for publisher registration endpoint

**Expected Result:**
- Burst of 5 allowed, then 429 Too Many Requests
- `Retry-After` header present on 429
- After waiting, new requests succeed
- C# implementation uses equivalent rate limiting

**Cleanup:** Stop broker.

---

### 4. Open Registration Flag — Broker Without Flag Rejects Register

**Setup:**
- Start broker **without** `-open-registration` (default)

**Steps:**
1. POST `/accounts/subscribers` with valid body
2. Expect 404 (endpoint not mounted)
3. Start broker **with** `-open-registration`
4. POST `/accounts/subscribers` — expect 201

**Expected Result:**
- Without flag: 404 on all `/accounts/*`, `/subscriptions/*`, `/publishers/topics/*` endpoints
- With flag: all interactive endpoints accessible

**Cleanup:** Stop both brokers.

---

### 5. Subscriber `/sub` — Subscribe to Topic

**Endpoint:** `PUT /subscriptions/{topic}` (requires subscriber token in `Authorization: Bearer`)

**Setup:**
- Register subscriber with `topics: "grades,news"` (token via Test 1)
- Register publisher for `grades,news`
- Start subscriber client with token on `grades` topic (live stream)

**Steps:**
1. `PUT /subscriptions/news` with subscriber token
   - Expect 201, `{"status": "subscribed", "topic": "news"}`
   - File `broker-data/.positions/subscriptions_<identity>.txt` contains `news`
2. `PUT /subscriptions/sports` (not in grant list)
   - Expect 403
3. `PUT /subscriptions/grades` (already implicitly subscribed via client)
   - Expect 200 `{"status": "already subscribed", "topic": "grades"}`
4. Register subscriber with `topics: "*"` (wildcard)
5. `PUT /subscriptions/anytopic` — expect 201 (wildcard allows any valid topic)
6. `PUT /subscriptions/invalid.name` — expect 400 (invalid topic name)

**Expected Result:**
- Within grant list: 201/200
- Outside grant list: 403
- Wildcard (`*`): allows any valid topic name
- Invalid topic name (fails `ValidTopic` / `Lab4Names.ValidTopic`): 400
- Active subscriptions persisted to `subscriptions_<identity>.txt`

**Cleanup:** Stop broker, stop client.

---

### 6. Subscriber `/unsub` — Unsubscribe (Position Preserved)

**Endpoint:** `DELETE /subscriptions/{topic}`

**Setup:**
- Register subscriber with `topics: "grades,news"` (token)
- Publish messages 1-5 to `grades`
- Subscribe to `grades` with token, ack up to id 3
- `PUT /subscriptions/news` (subscribe to news)
- Publish messages 1-3 to `news`

**Steps:**
1. `DELETE /subscriptions/news` — expect 200 `{"status": "unsubscribed", "topic": "news"}`
2. Verify position file for `news` still exists with last ack'd id (in `.positions/<identity>.json`)
3. Publish message 4 to `news` while unsubscribed
4. `PUT /subscriptions/news` (resubscribe)
5. Verify subscriber receives message 4 (no loss, no dup)

**Expected Result:**
- Unsubscribe removes topic from `subscriptions_<identity>.txt`
- Position (acknowledged id) preserved in `.positions/<identity>.json` via `Positions.Set(..., onlyForward=true)`
- Resubscribe replays from stored position — no loss, no duplicate
- Position never moves backward (late ack ignored)

**Cleanup:** Stop broker.

---

### 7. Subscriber `/topics` — List Current Subscriptions

**Endpoint:** `GET /subscriptions`

**Setup:**
- Register subscriber with `topics: "grades,news"`
- `PUT /subscriptions/grades`, `PUT /subscriptions/news`

**Steps:**
1. `GET /subscriptions` with subscriber token
2. Expect 200, JSON: `{"topics": ["grades", "news"], "identity": "id-..."}`

**Additional:**
- Register subscriber with `topics: "*"`
- `GET /subscriptions` before any explicit `/sub` — expect all broker topics listed
- `GET /subscriptions` after explicit `/sub` to some topics — expect those topics

**Expected Result:**
- Returns explicit subscriptions for limited accounts (from `subscriptions_<identity>.txt`)
- Returns all broker topics for wildcard accounts (from `ListTopics` / `GET /topics`)
- Topics sorted alphabetically

**Cleanup:** Stop broker.

---

### 8. Subscriber Live Stream Restart — `/sub` Change Takes Effect Without Process Restart

**Setup:**
- Register subscriber with `topics: "grades,news"` (token)
- Start subscriber client on `grades` with token (live stream running)
- Publish message "A" to `grades` — verify received

**Steps:**
1. `PUT /subscriptions/news` (while client is running on `grades`)
2. Start second subscriber client on `news` with same token
3. Publish message "B" to `news`
4. Verify second client receives "B" (live, from stored position = newest)
5. Stop first client, restart it on `grades` — verify it resumes from ack'd position

**Expected Result:**
- `/sub` takes effect immediately for new client connections
- Running streams unaffected (they continue on their topic)
- Stored position used on reconnect via `Positions.ContinueFrom`

**Cleanup:** Stop clients, stop broker.

---

### 9. Publisher `/enter` — Enter Topic

**Endpoint:** `POST /publishers/topics/{topic}` (requires publisher token)

**Setup:**
- Register publisher with `topics: "grades,*"` (can create)
- Register publisher with `topics: "news"` (limited)

**Steps:**
1. `POST /publishers/topics/sports` with `*` publisher token
   - Expect 201 `{"status": "entered", "topic": "sports"}`
   - File `broker-data/.positions/entered_<identity>.txt` contains `sports`
   - Publisher now owns `sports` (check `broker-data/sports/owner.txt` = publisher identity)
2. `POST /publishers/topics/sports` again — expect 200 `{"status": "already entered"}`
3. `POST /publishers/topics/weather` with limited publisher token — expect 403
4. `POST /publishers/topics/grades` with limited publisher token — expect 201 (listed topic)
5. `POST /publishers/topics/invalid.name` — expect 400

**Expected Result:**
- Allowed topic (listed or `*`): 201/200, ownership recorded if new topic via `Ownership.Create`
- Unallowed topic: 403
- Wildcard `*` in publisher grant: can enter any topic, becomes owner of new ones
- Invalid topic name: 400
- Entered topics persisted to `entered_<identity>.txt`

**Cleanup:** Stop broker.

---

### 10. Publisher `/leave` — Leave Topic

**Endpoint:** `DELETE /publishers/topics/{topic}`

**Setup:**
- Register publisher with `topics: "grades,*"`
- `POST /publishers/topics/sports` (enter, becomes owner)
- Publish message to `sports` — verify 202

**Steps:**
1. `DELETE /publishers/topics/sports` — expect 200 `{"status": "left", "topic": "sports"}`
2. Publish to `sports` with same token — expect 403 (no longer entered, not owner)
3. `DELETE /publishers/topics/sports` again — expect 404
4. `DELETE /publishers/topics/grades` (listed topic) — expect 200, but publisher can still publish to `grades` (listed topics are implicit via `Ownership.Decide`)

**Expected Result:**
- Removes topic from `entered_<identity>.txt`
- Publish to left topic rejected (unless also in grant list)
- Listed topics remain publishable after leave
- Ownership file (`owner.txt`) remains — publisher still owns the topic

**Cleanup:** Stop broker.

---

### 11. Publisher `/use` — Switch Target Topic for Plain Text Lines

**Context:** The publisher CLI (`lab4-http-publisher`, `lab4-grpc-publisher`, C# Publisher) accepts interactive commands. The new `/use` command switches the default topic for subsequent plain text lines.

**Setup:**
- Start publisher CLI with initial topic `grades` and token
- Register publisher with `topics: "grades,news,sports"`

**Steps:**
1. Type `/use news` — CLI acknowledges "Now publishing to topic=news."
2. Type plain text "message 1" — verify published to `news`
3. Type `/use sports` — CLI acknowledges
4. Type plain text "message 2" — verify published to `sports`
5. Type `/use invalid.name` — CLI shows help/error
6. Type `/topic grades` (existing command) — verify still works

**Expected Result:**
- `/use <topic>` switches default topic for plain lines
- Validates topic name format (`ValidTopic` / `Lab4Names.ValidTopic`)
- Does not send the command as a message
- Works alongside existing `/topic`, `/login`, `/quit` commands
- `//text` still sends a line starting with `/`

**Cleanup:** Exit publisher CLI.

---

### 12. Publisher `/topics` — List Entered Topics

**Context:** Publisher CLI command `/topics` lists topics the publisher has entered (via `/enter` or initially).

**Setup:**
- Start publisher CLI with topic `grades` and token for publisher with `topics: "grades,*"`
- `POST /publishers/topics/news` via API (or `/enter news` if CLI supports it)

**Steps:**
1. Type `/topics` in publisher CLI
2. Expect output listing: `grades` (initial), `news` (entered)
3. `/leave news` via API
4. Type `/topics` again — `news` no longer listed

**Expected Result:**
- Lists initial topic + entered topics (from `entered_<identity>.txt`)
- Updates dynamically after `/enter` and `/leave`

**Cleanup:** Exit publisher CLI.

---

### 13. Restart Persistence — Broker Restart Preserves All State

**Setup:**
- Register subscriber with `topics: "grades,news"` (token S1)
- Register publisher with `topics: "grades,*"` (token P1)
- Subscriber: `/sub grades`, `/sub news`, ack up to id 5 on grades, id 3 on news
- Publisher: `/enter sports`, publish 3 messages to sports
- Publish 10 messages to grades, 5 to news

**Steps:**
1. Stop broker gracefully (SIGINT/Ctrl+C)
2. Restart broker on same data directory with `-open-registration`
3. Verify:
   - `tokens.txt` and `subscribers.txt` unchanged (tokens still work)
   - Subscriber positions: grades=5, news=3 (in `.positions/<identity>.json`)
   - Subscriber active subscriptions: grades, news (in `subscriptions_<identity>.txt`)
   - Publisher entered topics: grades, sports (in `entered_<identity>.txt`)
   - Topic ownership: sports owned by publisher identity
   - Message journals intact (ids 1-10 grades, 1-5 news, 1-3 sports)

**Expected Result:**
- All files survive restart
- Tokens still authenticate (file re-read on every use via `credCache`)
- Positions, subscriptions, entered topics, ownership all preserved
- Journal replay works (`ReplayJournal`)

**Cleanup:** Stop broker.

---

### 14. Reconnect — Client `-reconnect` Re-applies Subscriptions/Entered Topics

**Context:** Subscriber and publisher CLIs support a `-reconnect` flag that, after a disconnect, re-applies current subscriptions (subscriber) or entered topics (publisher) using stored positions.

**Setup:**
- Register subscriber with `topics: "grades,news"` (token)
- Subscriber client started with `-reconnect` on `grades`
- `/sub news` via API
- Publisher with `topics: "grades,*"` started with `-reconnect`
- `/enter sports` via API

**Steps:**
1. Kill subscriber client (SIGTERM)
2. Restart subscriber client with same args + `-reconnect`
   - Verify it subscribes to both `grades` and `news` automatically
   - On `grades`: resumes from stored position
   - On `news`: starts from stored position (or newest if first time)
3. Kill publisher client
4. Restart publisher client with `-reconnect`
   - Verify it enters `sports` automatically (if CLI supports this)
   - Or verify it can publish to `sports` without re-entering

**Expected Result:**
- `-reconnect` restores active subscriptions/entered topics from broker-side files
- Positions used for resume via `Positions.ContinueFrom`
- No manual `/sub` or `/enter` needed after restart

**Cleanup:** Stop clients, stop broker.

---

### 15. Cross-Client Pairing — Go Subscriber ↔ C# Publisher, etc.

**Setup:**
- Start Go HTTP broker (or any of the 4)
- Register subscriber and publisher via admin (or self-register)

**Matrix (run each combination):**

| Subscriber | Publisher | Broker |
|------------|-----------|--------|
| Go HTTP    | C# HTTP   | Go HTTP |
| Go HTTP    | C# gRPC   | Go gRPC |
| Go gRPC    | C# HTTP   | Go HTTP |
| Go gRPC    | C# gRPC   | Go gRPC |
| C# HTTP    | Go HTTP   | C# HTTP |
| C# HTTP    | Go gRPC   | C# gRPC |
| C# gRPC    | Go HTTP   | C# HTTP |
| C# gRPC    | Go gRPC   | C# gRPC |

**Steps (for each row):**
1. Start broker of specified type
2. Register subscriber (admin or self-register) with token S
3. Register publisher with token P
4. Start subscriber client (lang/proto per matrix) with token S on topic `test`
5. Start publisher client (lang/proto per matrix) with token P on topic `test`
6. Publisher sends 5 messages
7. Verify subscriber receives all 5 in order
8. Test interactive features: `/sub`, `/unsub`, `/enter`, `/leave` via API from one client, verify other client sees effect

**Expected Result:**
- All 8 cross-language/protocol combinations work
- Interactive API calls from one client affect the other client's behavior
- Tokens, positions, subscriptions, ownership work identically across implementations (shared `Accounts.cs` / `tokens.go`)

**Cleanup:** Stop clients, stop broker.

---

## Test Organization

### New Phase Function

```python
def phase_interactive(broker_kind, proto):
    """Interactive Accounts & Topics: register, login, sub/unsub, enter/leave, persistence, reconnect, cross-client."""
    g = f"interactive-{broker_kind}-{proto}"
    # ... all tests above ...
```

### Main Entry Point Addition

In `main()`, add `"interactive"` to the default phases and the broker matrix loop:

```python
if "interactive" in phases:
    for kind in ("go", "cs"):
        for proto in ("http", "grpc"):
            phase_interactive(kind, proto)
```

### Cross-Client Phase (optional separate phase)

```python
def phase_cross_client(broker_kind, proto, sub_lang, pub_lang):
    g = f"cross-{broker_kind}-{proto}-sub-{sub_lang}-pub-{pub_lang}"
    # ... test 15 ...
```

Called from main:
```python
if "cross" in phases:
    for broker_kind in ("go", "cs"):
        for proto in ("http", "grpc"):
            for sub_lang in ("go", "cs"):
                for pub_lang in ("go", "cs"):
                    phase_cross_client(broker_kind, proto, sub_lang, pub_lang)
```

---

## Helper Functions Needed

Add to `lab4_suite.py`:

```python
def http_json(port, method, path, body_dict, token=None, timeout=10):
    """POST/PUT/DELETE/GET with JSON body and optional Bearer token."""
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = f"Bearer {token}"
    body = json.dumps(body_dict).encode() if body_dict else None
    return http_req(port, method, path, body=body, headers=headers, timeout=timeout)

def register_account(port, is_sub, password, topics=""):
    """POST /accounts/subscribers or /accounts/publishers."""
    path = "/accounts/subscribers" if is_sub else "/accounts/publishers"
    return http_json(port, "POST", path, {"password": password, "topics": topics})

def login_account(port, token):
    """POST /accounts/login."""
    return http_json(port, "POST", "/accounts/login", {"token": token})

def sub_subscribe(port, token, topic):
    """PUT /subscriptions/{topic}."""
    return http_json(port, "PUT", f"/subscriptions/{topic}", None, token=token)

def sub_unsubscribe(port, token, topic):
    """DELETE /subscriptions/{topic}."""
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=10)
    try:
        conn.request("DELETE", f"/subscriptions/{topic}", headers={"Authorization": f"Bearer {token}"})
        r = conn.getresponse()
        return r.status, r.read()
    finally:
        conn.close()

def sub_list(port, token):
    """GET /subscriptions."""
    return http_json(port, "GET", "/subscriptions", None, token=token)

def pub_enter(port, token, topic):
    """POST /publishers/topics/{topic}."""
    return http_json(port, "POST", f"/publishers/topics/{topic}", None, token=token)

def pub_leave(port, token, topic):
    """DELETE /publishers/topics/{topic}."""
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=10)
    try:
        conn.request("DELETE", f"/publishers/topics/{topic}", headers={"Authorization": f"Bearer {token}"})
        r = conn.getresponse()
        return r.status, r.read()
    finally:
        conn.close()
```

---

## gRPC Broker Considerations

For gRPC brokers, the interactive endpoints must be exposed via:
1. **HTTP gateway** (e.g., `grpc-gateway`) — same HTTP endpoints, proxied to gRPC
2. **Or native gRPC service methods** added to `broker.proto` and implemented in `BrokerService`

If gRPC brokers don't implement HTTP gateway, the interactive tests for gRPC will:
- Use gRPC equivalents if service methods exist
- Or be marked as TODO until the gateway/methods are added

**Current state**: Neither Go gRPC broker nor C# gRPC broker has these endpoints. Implementation must add them.

---

## Verification Checklist Per Test

| Test | Verification Points |
|------|---------------------|
| 1. Register | Token format `label_pbkdf2...`, file line format, hash algorithm (600k iter), label derivation |
| 2. Login | Valid token → account info; invalid → 401; malformed → 400; publisher includes `canCreate` |
| 3. Rate Limit | 429 after burst, `Retry-After` header, recovery after wait |
| 4. Open Flag | 404 without flag, 201 with flag |
| 5. /sub | 201 allowed, 403 denied, 200 already, wildcard works, 400 invalid |
| 6. /unsub | Position file unchanged (`.positions/<id>.json`), replay from position on resub, no loss/dup |
| 7. /topics | Lists explicit subs; wildcard lists all broker topics; sorted |
| 8. Live Restart | New client gets live stream immediately; running stream unaffected |
| 9. /enter | 201 allowed, ownership recorded in `owner.txt`, 403 denied, 400 invalid |
| 10. /leave | 200 left, 403 publish after leave, 404 double leave, listed topics still work |
| 11. /use (CLI) | Switches default topic, validates name, not sent as message |
| 12. /topics (CLI) | Lists initial + entered, updates after leave |
| 13. Restart | All files intact, tokens work, positions/subscriptions/entered/ownership preserved |
| 14. Reconnect | Auto-restores subs/entered, uses stored positions |
| 15. Cross-Client | All 8 combinations work, interactive API affects both clients |

---

## Risks & Notes

1. **gRPC Interactive Endpoints** — Not yet implemented in any broker. Must be added to both Go and C# gRPC brokers (via HTTP gateway or native gRPC methods).
2. **CLI Commands `/use`, `/topics`, `/enter`, `/leave`** — Not yet implemented in publisher/subscriber CLIs (4 implementations: Go HTTP, Go gRPC, C# HTTP, C# gRPC).
3. **`-reconnect` Flag** — Not yet implemented in CLIs. Test 14 assumes this feature.
4. **Rate Limiter** — Go broker uses `rate.NewLimiter(rate.Every(time.Second), 5)`. C# broker needs equivalent (`System.Threading.RateLimiter` or custom).
5. **File Paths** — Interactive state stored in `broker-data/.positions/` (subscriptions_<id>.txt, entered_<id>.txt). Ensure tests use correct paths.
6. **Shared Code** — `Accounts.cs` / `tokens.go` / `accounts.go` / `ownership.go` / `admin.go` are **copied** between `part1-http` and `part2-grpc`. Any fix must be applied to both.
7. **Cross-Client** — Requires all 4 broker binaries and 4 client binaries built. The test matrix is 8 combinations × 4 brokers = 32 test runs for full coverage.

---

## Implementation Order (Suggested)

1. Add helper functions to `lab4_suite.py`
2. Implement interactive endpoints in **Go HTTP broker** (`part1-http/go/broker/main.go`):
   - `-open-registration` flag
   - `/accounts/*` (register, login)
   - `/subscriptions/*` (sub, unsub, list)
   - `/publishers/topics/*` (enter, leave)
   - Rate limiter
   - State file persistence in `.positions/`
3. Add CLI commands to **Go HTTP publisher/subscriber** (`/use`, `/topics`, `/enter`, `/leave`, `-reconnect`)
4. Implement same in **C# HTTP broker** (`part1-http/broker/Program.cs`)
5. Add CLI commands to **C# HTTP publisher/subscriber**
6. Implement in **Go gRPC broker** (add HTTP gateway or native gRPC methods)
7. Add CLI commands to **Go gRPC publisher/subscriber**
8. Implement in **C# gRPC broker**
9. Add CLI commands to **C# gRPC publisher/subscriber**
10. Add `phase_interactive` to `lab4_suite.py`, run against Go HTTP first
11. Extend to all 4 brokers, fix failures
12. Add `phase_cross_client` matrix
13. Run full suite, fix failures