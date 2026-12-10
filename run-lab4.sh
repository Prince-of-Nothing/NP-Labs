#!/usr/bin/env bash
# Lab 4 — Message Broker manual runner
#
# This is the friendly wrapper around the six Lab 4 console programs:
#   part1-http: broker, publisher, subscriber
#   part2-grpc: broker, publisher, subscriber
#
# The lab is not one program: each protocol has a broker that must stay
# running while subscribers and publishers connect to it.
#
# Quick start, on Linux, macOS or Git Bash on Windows (Go 1.26 or later is needed once, to build):
#   ./run-lab4.sh            the menu: demos, brokers, subscribers, publishers, admin
#   ./run-lab4.sh demo       a complete local demo (both protocols) with PASS/FAIL lines
#   ./run-lab4.sh demo http  or only one protocol: http, grpc
#   (first time: chmod +x run-lab4.sh, or run it with: bash run-lab4.sh demo)
#
# The binaries are built for this computer into dist/<system>-<processor>, for example
# dist/linux-amd64 or dist/darwin-arm64, and rebuilt when the Go sources change. The
# first broker or demo copies the sample tokens and accounts (Lab4/*.example.txt) into the
# work folder. Nothing is installed; everything runs from this folder.
#
# Individual roles (open 3 terminals):
#   ./run-lab4.sh broker http
#   ./run-lab4.sh subscribe http http://127.0.0.1:8080 grades
#   ./run-lab4.sh publish http http://127.0.0.1:8080 grades Phone tok-phone
#
# A subscriber can follow several topics, and a named subscriber also receives the
# messages it missed while it was away:
#   ./run-lab4.sh subscribe http http://127.0.0.1:8080 grades,news
#   ./run-lab4.sh subscribe http http://127.0.0.1:8080 grades,news phone
#
# Subscriber accounts and administration (optional, beyond the assignment): the broker can
# keep a subscriber's position, and the brokers' tokens and accounts can be edited while
# they run. The commands are those of "broker admin" (see RUN-LAB4.md):
#   ./run-lab4.sh admin http publishers list
#   ./run-lab4.sh admin http publishers add ana grades,news
#   ./run-lab4.sh admin http subscribers add alice
#   ./run-lab4.sh subscribe http http://127.0.0.1:8080 grades - <token of alice>
#
# Other commands: check, build (always rebuilds), stop, status, tunnel.
#
# On Windows use run-lab4.cmd or run-lab4.ps1 (PowerShell) instead.

set -u

REPO="${LAB4_REPO:-$(cd "$(dirname "$0")" && pwd)}"

# The folder for this computer's binaries: dist/linux-amd64, dist/linux-arm64, dist/darwin-arm64,
# dist/windows-amd64 and so on. On Windows (Git Bash, MSYS, Cygwin) the programs end in .exe.
detect_platform() {
  local os arch
  case "$(uname -s)" in
    Linux) os=linux ;;
    Darwin) os=darwin ;;
    MINGW*|MSYS*|CYGWIN*) os=windows ;;
    *) echo "ERROR unsupported system: $(uname -s)" >&2; exit 1 ;;
  esac
  case "$(uname -m)" in
    x86_64|amd64) arch=amd64 ;;
    arm64|aarch64) arch=arm64 ;;
    *) echo "ERROR unsupported processor: $(uname -m)" >&2; exit 1 ;;
  esac
  PLATFORM="$os-$arch"
  EXE=""
  [ "$os" = windows ] && EXE=".exe"
}
detect_platform
BIN="${LAB4_BIN:-$REPO/dist/$PLATFORM}"
WORK="${LAB4_WORK:-$HOME/lab4-manual}"
HTTP_PORT="${LAB4_HTTP_PORT:-8080}"
GRPC_PORT="${LAB4_GRPC_PORT:-5000}"
DEMO_HTTP_PORT="${LAB4_DEMO_HTTP_PORT:-18080}"
DEMO_GRPC_PORT="${LAB4_DEMO_GRPC_PORT:-15000}"
# The tokens file of the "broker" command. Default: <work dir>/<proto>-broker/tokens.txt.
# The runner creates it only when it is missing and never overwrites it.
TOKENS="${LAB4_TOKENS:-}"

BIN_NAMES="http-broker http-publisher http-subscriber grpc-broker grpc-publisher grpc-subscriber"

if [ -t 1 ]; then
  C_RESET=$'\033[0m'; C_OK=$'\033[32m'; C_BAD=$'\033[31m'; C_INFO=$'\033[36m'; C_DIM=$'\033[2m'
else
  C_RESET=""; C_OK=""; C_BAD=""; C_INFO=""; C_DIM=""
fi

PIDS=()
FAILS=0
BROKER_PID=""
SUB_PID=""

say()  { printf '%s\n' "$*"; }
info() { printf '%s%s%s\n' "$C_INFO" "$*" "$C_RESET"; }
ok()   { printf '%sPASS%s %s\n' "$C_OK" "$C_RESET" "$*"; }
bad()  { printf '%sFAIL%s %s\n' "$C_BAD" "$C_RESET" "$*"; FAILS=$((FAILS + 1)); }
die()  { printf '%sERROR%s %s\n' "$C_BAD" "$C_RESET" "$*" >&2; exit 1; }

cleanup() {
  local p
  for p in "${PIDS[@]:-}"; do
    [ -n "$p" ] && kill "$p" 2>/dev/null || true
  done
}
trap cleanup EXIT INT TERM

need_cmd() {
  command -v "$1" >/dev/null 2>&1 || die "missing command: $1"
}

# ---------------------------------------------------------------- binaries

bins_missing() {
  local p
  for p in $BIN_NAMES; do
    [ -x "$BIN/lab4-$p$EXE" ] || return 0
  done
  return 1
}

# True when a Go source file is newer than one of the binaries, so the binaries
# no longer match the code. Only checked when Go is installed (the phone may only
# have the prebuilt binaries).
bins_stale() {
  command -v go >/dev/null 2>&1 || return 1
  [ -d "$REPO/Lab4/part1-http/go" ] && [ -d "$REPO/Lab4/part2-grpc/go" ] || return 1
  local p newer
  for p in $BIN_NAMES; do
    [ -x "$BIN/lab4-$p$EXE" ] || continue
    newer=$(find "$REPO/Lab4/part1-http/go" "$REPO/Lab4/part2-grpc/go" -name '*.go' -newer "$BIN/lab4-$p$EXE" -print -quit 2>/dev/null)
    [ -n "$newer" ] && return 0
  done
  return 1
}

# ensure_bins builds the binaries when they are missing or older than the Go
# sources. "ensure_bins force" always rebuilds (the build command).
ensure_bins() {
  local force="${1:-}"
  chmod +x "$BIN"/lab4-* 2>/dev/null || true   # binaries copied from another machine may lose the x bit
  if [ "$force" != force ] && ! bins_missing && ! bins_stale; then
    return 0
  fi
  if [ "$force" = force ]; then
    info "Building the Lab 4 binaries with Go..."
  elif bins_missing; then
    info "Lab 4 binaries not found in $BIN; building them with Go..."
  else
    info "The Go sources are newer than the binaries in $BIN; rebuilding..."
  fi
  need_cmd go
  mkdir -p "$BIN"
  (
    cd "$REPO/Lab4/part1-http/go" || exit 1
    CGO_ENABLED=0 go build -o "$BIN/lab4-http-broker$EXE" ./broker || exit 1
    CGO_ENABLED=0 go build -o "$BIN/lab4-http-publisher$EXE" ./publisher || exit 1
    CGO_ENABLED=0 go build -o "$BIN/lab4-http-subscriber$EXE" ./subscriber || exit 1
    cd "$REPO/Lab4/part2-grpc/go" || exit 1
    CGO_ENABLED=0 go build -o "$BIN/lab4-grpc-broker$EXE" ./broker || exit 1
    CGO_ENABLED=0 go build -o "$BIN/lab4-grpc-publisher$EXE" ./publisher || exit 1
    CGO_ENABLED=0 go build -o "$BIN/lab4-grpc-subscriber$EXE" ./subscriber || exit 1
  ) || die "Go build failed"
  chmod +x "$BIN"/lab4-*
}

# ---------------------------------------------------------------- tokens and accounts

# On the first run a broker folder gets the sample tokens and accounts of the lab (Lab4/*.example.txt).
# An existing file is never touched.
ensure_config() {
  local tokens="$1" subs="${2:-}"
  mkdir -p "$(dirname "$tokens")"
  if [ ! -e "$tokens" ]; then
    if [ -f "$REPO/Lab4/tokens.example.txt" ]; then cp "$REPO/Lab4/tokens.example.txt" "$tokens"; else write_tokens "$tokens"; fi
  fi
  if [ -n "$subs" ] && [ ! -e "$subs" ] && [ -f "$REPO/Lab4/subscribers.example.txt" ]; then
    cp "$REPO/Lab4/subscribers.example.txt" "$subs"
  fi
}

# Creates the tokens file only when it is missing. An existing file is never
# touched, so what you edit stays. The brokers read it again on every publish.
write_tokens() {
  local file="$1"
  [ -e "$file" ] && return 0
  mkdir -p "$(dirname "$file")"
  cat > "$file" <<'EOF'
tok-teacher teacher grades,news,sports,alerts
tok-phone phone grades
tok-cs cs csharpcheck
EOF
  # the tokens are stored as hashes, the same as "broker admin publishers hash" does
  "$BIN/lab4-http-broker$EXE" admin -tokens "$file" publishers hash >/dev/null
}

# ---------------------------------------------------------------- helpers

stop_pid() {
  local pid="${1:-}"
  [ -n "$pid" ] && kill "$pid" 2>/dev/null || true
  [ -n "$pid" ] && wait "$pid" 2>/dev/null || true
}

# kill -9: the process gets no chance to save anything on the way out.
crash_pid() {
  local pid="${1:-}"
  [ -n "$pid" ] && kill -9 "$pid" 2>/dev/null || true
  [ -n "$pid" ] && wait "$pid" 2>/dev/null || true
}

stop_lab_processes() {
  local pids
  pids=$(ps -eo pid=,args= 2>/dev/null | awk -v b="$BIN/lab4-" 'index($0,b) && $2 !~ /awk|grep/ {print $1}')
  if [ -n "$pids" ]; then
    # shellcheck disable=SC2086
    kill $pids 2>/dev/null || true
    say "Stopped: $pids"
  else
    say "No Lab 4 processes are running."
  fi
}

# topic_stat <dir> <topic> prints "<count> <last id>" for the messages saved on
# disk. The broker keeps the newest messages in messages.journal (one JSON line per
# message, flushed at every publish) and folds them into messages.json every 100
# messages, so both files are read. A last line cut short by a crash is ignored.
topic_stat() {
  python3 - "$1/data/$2" <<'PY'
import json, os, sys
d = sys.argv[1]
ids = set()
try:
    for m in json.load(open(os.path.join(d, "messages.json"), encoding="utf-8")):
        ids.add(m["id"])
except Exception:
    pass
try:
    for line in open(os.path.join(d, "messages.journal"), encoding="utf-8"):
        try:
            ids.add(json.loads(line)["id"])
        except Exception:
            pass
except Exception:
    pass
print(len(ids), max(ids) if ids else 0)
PY
}

assert_eq() {
  local got="$1" want="$2" label="$3"
  if [ "$got" = "$want" ]; then ok "$label ($got)"; else bad "$label (got '$got', want '$want')"; fi
}

assert_contains() {
  local haystack="$1" needle="$2" label="$3"
  case "$haystack" in
    *"$needle"*) ok "$label" ;;
    *) bad "$label (missing: $needle)" ;;
  esac
}

# wait_log <file> <text> [seconds]: wait until the file contains the text.
wait_log() {
  local file="$1" text="$2" n=$(( ${3:-5} * 10 )) i
  for i in $(seq 1 "$n"); do
    grep -qF -- "$text" "$file" 2>/dev/null && return 0
    sleep 0.1
  done
  return 1
}

wait_http() {
  local port="$1" i
  for i in $(seq 1 60); do
    if curl -sS --max-time 1 "http://127.0.0.1:$port/topics" >/dev/null 2>&1; then return 0; fi
    sleep 0.1
  done
  die "HTTP broker did not start on port $port"
}

# client_addr <proto> <port>: the address the clients use on this machine.
client_addr() {
  if [ "$1" = http ]; then printf 'http://127.0.0.1:%s' "$2"; else printf '127.0.0.1:%s' "$2"; fi
}

http_post() {
  local port="$1" topic="$2" token="$3" body="$4"
  local args=(-sS -o /dev/null -w '%{http_code}' -X POST
              -H 'Content-Type: application/json' --data "$body")
  [ -n "$token" ] && args+=(-H "Authorization: Bearer $token")
  curl "${args[@]}" "http://127.0.0.1:$port/topics/$topic/messages" 2>/dev/null || true
}

# publish_one <proto> <port> <topic> <token> <body>: one message. Prints the HTTP
# status (HTTP) or the publisher's output (gRPC).
publish_one() {
  local proto="$1" port="$2" topic="$3" token="$4" body="$5"
  if [ "$proto" = http ]; then
    http_post "$port" "$topic" "$token" "{\"sender\":\"x\",\"body\":\"$body\"}"
  elif [ -n "$token" ]; then
    printf '%s\n' "$body" | "$BIN/lab4-grpc-publisher$EXE" "127.0.0.1:$port" "$topic" Phone "$token" 2>&1 || true
  else
    printf '%s\n' "$body" | "$BIN/lab4-grpc-publisher$EXE" "127.0.0.1:$port" "$topic" Phone 2>&1 || true
  fi
}

# accepted <proto> <result of publish_one>: true when the broker accepted the message.
accepted() {
  if [ "$1" = http ]; then [ "$2" = 202 ]; else case "$2" in *"Published id="*) true ;; *) false ;; esac; fi
}

# start_broker <proto> <dir> <port> <log>: sets BROKER_PID.
start_broker() {
  local proto="$1" dir="$2" port="$3" log="$4"
  "$BIN/lab4-$proto-broker$EXE" -addr "127.0.0.1:$port" -data "$dir/data" -tokens "$dir/tokens.txt" \
    -subscribers "$dir/subscribers.txt" >"$log" 2>&1 &
  BROKER_PID=$!
  PIDS+=("$BROKER_PID")
  if [ "$proto" = http ]; then wait_http "$port"; else sleep 1; fi
}

# start_sub <proto> <dir> <port> <log> <topics> [name]: sets SUB_PID. It runs in
# <dir>, where a named subscriber keeps its subscriber-<name>.state file.
start_sub() {
  local proto="$1" dir="$2" port="$3" log="$4" topics="$5" name="${6:-}" token="${7:-}"
  local args=("$(client_addr "$proto" "$port")" "$topics")
  if [ -n "$token" ]; then args+=("${name:--}" "$token"); elif [ -n "$name" ]; then args+=("$name"); fi
  ( cd "$dir" && exec "$BIN/lab4-$proto-subscriber$EXE" "${args[@]}" ) >"$log" 2>&1 &
  SUB_PID=$!
  PIDS+=("$SUB_PID")
}

# ---------------------------------------------------------------- the demo

demo() {
  local proto="$1" label port dir
  if [ "$proto" = http ]; then label=HTTP; port="$DEMO_HTTP_PORT"; else label=gRPC; port="$DEMO_GRPC_PORT"; fi
  need_cmd python3
  [ "$proto" = http ] && need_cmd curl
  dir="$WORK/$proto-demo-$(date +%H%M%S)"
  mkdir -p "$dir"
  write_tokens "$dir/tokens.txt"
  local addr
  addr="$(client_addr "$proto" "$port")"
  info "=== $label demo on port $port ==="
  info "work dir: $dir"

  start_broker "$proto" "$dir" "$port" "$dir/broker.log"
  start_sub "$proto" "$dir" "$port" "$dir/sub1.log" grades
  sleep 1

  # Task 1: publish and deliver
  {
    echo "hello from the $label publisher 1"
    echo "hello from the $label publisher 2"
    echo "hello from the $label publisher 3"
  } | "$BIN/lab4-$proto-publisher$EXE" "$addr" grades Phone tok-phone >"$dir/pub1.log" 2>&1
  sleep 1
  local sub_count
  sub_count=$(grep -c '^\[' "$dir/sub1.log" 2>/dev/null || true)
  assert_eq "$sub_count" "3" "$label Task 1: subscriber received 3 messages"

  # Task 3: strangers
  local no badtok wrong valid
  no=$(publish_one "$proto" "$port" grades "" "no token")
  badtok=$(publish_one "$proto" "$port" grades tok-bogus "bad token")
  wrong=$(publish_one "$proto" "$port" news tok-phone "wrong topic")
  valid=$(publish_one "$proto" "$port" grades tok-phone "valid")
  if [ "$proto" = http ]; then
    assert_eq "$no" "401" "$label Task 3: no token"
    assert_eq "$badtok" "401" "$label Task 3: unknown token"
    assert_eq "$wrong" "403" "$label Task 3: wrong topic"
    assert_eq "$valid" "202" "$label Task 3: allowed token"
  else
    assert_contains "$no" "Unauthenticated" "$label Task 3: no token"
    assert_contains "$badtok" "Unauthenticated" "$label Task 3: unknown token"
    assert_contains "$wrong" "PermissionDenied" "$label Task 3: wrong topic"
    assert_contains "$valid" "Published id=4" "$label Task 3: allowed token"
  fi
  sleep 1
  stop_pid "$SUB_PID"

  # tokens.txt is read on every publish: an edit applies at once, without a restart
  local live1 live2 live3
  live1=$(publish_one "$proto" "$port" news tok-live-0001 "live 1")
  "$BIN/lab4-$proto-broker$EXE" admin -tokens "$dir/tokens.txt" publishers add live news tok-live-0001 >/dev/null
  live2=$(publish_one "$proto" "$port" news tok-live-0001 "live 2")
  "$BIN/lab4-$proto-broker$EXE" admin -tokens "$dir/tokens.txt" publishers remove live >/dev/null
  live3=$(publish_one "$proto" "$port" news tok-live-0001 "live 3")
  if accepted "$proto" "$live1"; then bad "$label tokens.txt: unknown token before the edit (was accepted)"; else ok "$label tokens.txt: token not in the file is refused"; fi
  if accepted "$proto" "$live2"; then ok "$label tokens.txt: token added to the file works at once, no restart"; else bad "$label tokens.txt: added token still refused"; fi
  if accepted "$proto" "$live3"; then bad "$label tokens.txt: removed token still works"; else ok "$label tokens.txt: token removed from the file is refused at once"; fi

  # one subscriber, several topics
  start_sub "$proto" "$dir" "$port" "$dir/subm.log" news,sports
  sleep 1
  publish_one "$proto" "$port" news tok-teacher "multi-news" >/dev/null
  publish_one "$proto" "$port" sports tok-teacher "multi-sports" >/dev/null
  sleep 1
  stop_pid "$SUB_PID"
  local subm
  subm=$(cat "$dir/subm.log")
  assert_contains "$subm" "[news] teacher: multi-news" "$label several topics: one subscriber got the news message"
  assert_contains "$subm" "[sports] teacher: multi-sports" "$label several topics: the same subscriber got the sports message"

  # an account (extension beyond the assignment): the broker keeps the position, so a session
  # without a state file also catches up. The admin command creates the account.
  local adm=("$BIN/lab4-$proto-broker$EXE" admin -tokens "$dir/tokens.txt" -subscribers "$dir/subscribers.txt" -data "$dir/data")
  "${adm[@]}" subscribers add demo sports sub-demo-token-0001 >"$dir/admin.log" 2>&1
  assert_contains "$("${adm[@]}" subscribers list 2>&1)" "demo" "$label accounts: the admin command created the account"
  start_sub "$proto" "$dir" "$port" "$dir/acc1.log" sports - sub-demo-token-0001
  wait_log "$dir/acc1.log" "resuming" 5 || true
  stop_pid "$SUB_PID"
  publish_one "$proto" "$port" sports tok-teacher "account 1 (session away)" >/dev/null
  publish_one "$proto" "$port" sports tok-teacher "account 2 (session away)" >/dev/null
  start_sub "$proto" "$dir" "$port" "$dir/acc2.log" sports - sub-demo-token-0001
  wait_log "$dir/acc2.log" "account 2" 5 || true
  sleep 1
  stop_pid "$SUB_PID"
  local acc2
  acc2=$(cat "$dir/acc2.log")
  assert_contains "$acc2" "account 1 (session away)" "$label accounts: missed message 1 delivered to the account"
  assert_contains "$acc2" "account 2 (session away)" "$label accounts: missed message 2 delivered to the account"
  start_sub "$proto" "$dir" "$port" "$dir/acc3.log" sports - sub-demo-token-0001
  wait_log "$dir/acc3.log" "resuming" 5 || true
  sleep 1
  stop_pid "$SUB_PID"
  assert_contains "$(cat "$dir/acc3.log")" "0 missed" "$label accounts: acknowledged messages are not sent again"
  start_sub "$proto" "$dir" "$port" "$dir/acc4.log" sports - sub-not-an-account
  sleep 1
  stop_pid "$SUB_PID"
  if [ "$proto" = http ]; then
    assert_contains "$(cat "$dir/acc4.log")" "401" "$label accounts: an unknown account token is refused"
  else
    assert_contains "$(cat "$dir/acc4.log")" "Unauthenticated" "$label accounts: an unknown account token is refused"
  fi

  # a named subscriber receives what was published while it was away
  start_sub "$proto" "$dir" "$port" "$dir/tab1.log" alerts tab
  wait_log "$dir/tab1.log" "First start" 5 || true
  stop_pid "$SUB_PID"
  publish_one "$proto" "$port" alerts tok-teacher "alert 1 (subscriber away)" >/dev/null
  publish_one "$proto" "$port" alerts tok-teacher "alert 2 (subscriber away)" >/dev/null
  start_sub "$proto" "$dir" "$port" "$dir/tab2.log" alerts tab
  wait_log "$dir/tab2.log" "alert 2" 5 || true
  stop_pid "$SUB_PID"
  local tab2
  tab2=$(cat "$dir/tab2.log")
  assert_contains "$tab2" "alert 1 (subscriber away)" "$label resume: missed message 1 delivered after the subscriber came back"
  assert_contains "$tab2" "alert 2 (subscriber away)" "$label resume: missed message 2 delivered after the subscriber came back"
  # no name, no replay: an unnamed subscriber starts with new messages only
  start_sub "$proto" "$dir" "$port" "$dir/plain.log" alerts
  sleep 1
  stop_pid "$SUB_PID"
  assert_eq "$(grep -c '^\[' "$dir/plain.log" 2>/dev/null || true)" "0" "$label resume: an unnamed subscriber gets no old messages"
  # one more message while the named subscriber is away, then the broker crashes
  publish_one "$proto" "$port" alerts tok-teacher "alert 3 (broker restarts)" >/dev/null

  # Task 2: persistence. kill -9 gives the broker no chance to save on exit.
  local count last
  read -r count last <<<"$(topic_stat "$dir" grades)"
  assert_eq "$count" "4" "$label Task 2: 4 messages saved on disk before the crash"
  info "Crashing the broker with kill -9 ..."
  crash_pid "$BROKER_PID"
  start_broker "$proto" "$dir" "$port" "$dir/broker-restart.log"
  start_sub "$proto" "$dir" "$port" "$dir/sub2.log" grades
  sleep 1
  echo "after restart" | "$BIN/lab4-$proto-publisher$EXE" "$addr" grades Phone tok-phone >"$dir/pub2.log" 2>&1
  sleep 1
  read -r count last <<<"$(topic_stat "$dir" grades)"
  assert_eq "$count" "5" "$label Task 2: 5 messages saved after the restart"
  assert_eq "$last" "5" "$label Task 2: next id is 5"
  stop_pid "$SUB_PID"

  # the named subscriber comes back after the broker restart and still gets alert 3
  start_sub "$proto" "$dir" "$port" "$dir/tab3.log" alerts tab
  wait_log "$dir/tab3.log" "alert 3" 5 || true
  stop_pid "$SUB_PID"
  assert_contains "$(cat "$dir/tab3.log")" "alert 3 (broker restarts)" "$label resume: a message published before the crash reaches the subscriber after the restart"

  say ""
  info "--- subscriber (before restart) ---"; cat "$dir/sub1.log"
  info "--- publisher ---"; cat "$dir/pub1.log"
  info "--- one subscriber, topics news and sports ---"; cat "$dir/subm.log"
  info "--- subscriber account 'demo', back after being away ---"; cat "$dir/acc2.log"
  info "--- named subscriber 'tab', back after being away ---"; cat "$dir/tab2.log"
  info "--- subscriber (after restart) ---"; cat "$dir/sub2.log"
  info "--- named subscriber 'tab', back after the broker restart ---"; cat "$dir/tab3.log"
  info "--- auth ---"
  if [ "$proto" = http ]; then
    say "no-token=$no bad-token=$badtok wrong-topic=$wrong allowed=$valid"
  else
    say "no-token: $(echo "$no" | tail -1)"
    say "bad-token: $(echo "$badtok" | tail -1)"
    say "wrong-topic: $(echo "$wrong" | tail -1)"
    say "allowed: $(echo "$valid" | tail -1)"
  fi
  info "logs: $dir"

  stop_pid "$BROKER_PID"
  if [ "$FAILS" -eq 0 ]; then info "$label demo finished: all checks passed."; else info "$label demo finished with failures."; fi
}

# ---------------------------------------------------------------- commands

cmd_check() {
  say "repo:       $REPO"
  say "binaries:   $BIN"
  say "work dir:   $WORK"
  say "HTTP port:  $HTTP_PORT"
  say "gRPC port:  $GRPC_PORT"
  say "os:         $(uname -srm 2>/dev/null || true)"
  say "go:         $(go version 2>/dev/null || echo 'not installed')"
  say "curl:       $(curl --version 2>/dev/null | head -1 || echo 'not installed')"
  say "python3:    $(python3 --version 2>/dev/null || echo 'not installed')"
  say "ssh:        $(ssh -V 2>&1 | head -1 || echo 'not installed')"
  say ""
  local missing=0 p
  for p in $BIN_NAMES; do
    if [ -x "$BIN/lab4-$p$EXE" ]; then say "  ok  $BIN/lab4-$p"; else say "  MISSING  $BIN/lab4-$p"; missing=1; fi
  done
  if [ "$missing" -eq 0 ]; then
    ok "All six Lab 4 binaries are present."
    if bins_stale; then say "  The Go sources are newer than the binaries: they are rebuilt on the next run ($0 build does it now)."; fi
  else
    bad "Some binaries are missing; run: $0 build"
  fi
}

cmd_build() {
  ensure_bins force
  ok "Lab 4 binaries built in $BIN"
}

cmd_broker() {
  local proto="${1:-http}"
  local default_addr
  if [ "$proto" = "grpc" ]; then default_addr="0.0.0.0:$GRPC_PORT"; else default_addr="0.0.0.0:$HTTP_PORT"; fi
  local addr="${2:-$default_addr}"
  local dir="${3:-$WORK/$proto-broker}"
  local tokens="${TOKENS:-$dir/tokens.txt}"
  ensure_bins
  mkdir -p "$dir"
  ensure_config "$tokens" "$dir/subscribers.txt"
  say "Broker: $proto on $addr"
  say "Data:   $dir/data"
  say "Tokens: $tokens (read on every publish: edit it while the broker runs)"
  say "Accounts: $dir/subscribers.txt (optional, read on every subscribe; see: $0 admin $proto)"
  say "Local clients: http://127.0.0.1:${addr##*:} (HTTP) or 127.0.0.1:${addr##*:} (gRPC)"
  say "Press Ctrl+C to stop."
  if [ "$proto" = "http" ]; then
    exec "$BIN/lab4-http-broker$EXE" -addr "$addr" -data "$dir/data" -tokens "$tokens" -subscribers "$dir/subscribers.txt"
  else
    exec "$BIN/lab4-grpc-broker$EXE" -addr "$addr" -data "$dir/data" -tokens "$tokens" -subscribers "$dir/subscribers.txt"
  fi
}

# admin <http|grpc> <group> <command> [arguments]: lists, adds and removes the tokens
# (publishers) and accounts (subscribers) of the broker started with "broker", and more.
# It edits the same files the broker reads, so it works while the broker runs.
cmd_admin() {
  local proto="${1:-}"
  case "$proto" in
    http|grpc) shift ;;
    *) die "usage: $0 admin <http|grpc> <group> <command> [arguments]   (for example: $0 admin http publishers list)" ;;
  esac
  local dir="$WORK/$proto-broker"
  local tokens="${TOKENS:-$dir/tokens.txt}"
  ensure_bins
  mkdir -p "$dir"
  ensure_config "$tokens" "$dir/subscribers.txt"
  exec "$BIN/lab4-$proto-broker$EXE" admin -tokens "$tokens" -subscribers "$dir/subscribers.txt" -data "$dir/data" "$@"
}

# subscribe <http|grpc> <broker-url> [topic[,topic...]] [name] [token]
cmd_subscribe() {
  local proto="${1:-http}"
  local url="${2:-}"
  local topics="${3:-grades}"
  local name="${4:-}"
  local token="${5:-}"
  [ -n "$url" ] || die "usage: $0 subscribe <http|grpc> <broker-url> [topic[,topic...]] [name] [token]"
  ensure_bins
  local args=()
  if [ -n "$token" ]; then
    # a subscriber account: the broker keeps the position, so no state file is used
    args+=("${name:--}" "$token")
    say "Subscriber account: the broker remembers the last message you acknowledged on each topic,"
    say "and the next start with the same token also receives what was published meanwhile."
  elif [ -n "$name" ]; then
    args+=("$name")
    say "Named subscriber '$name': the last message of each topic is kept in ./subscriber-$name.state,"
    say "and the next start with the same name also receives what was published meanwhile."
  fi
  if [ "$proto" = "http" ]; then
    case "$url" in http://*|https://*) ;; *) url="http://$url" ;; esac
    exec "$BIN/lab4-http-subscriber$EXE" "$url" "$topics" ${args[@]+"${args[@]}"}
  else
    url="${url#http://}"; url="${url#https://}"
    exec "$BIN/lab4-grpc-subscriber$EXE" "$url" "$topics" ${args[@]+"${args[@]}"}
  fi
}

cmd_publish() {
  local proto="${1:-http}"
  local url="${2:-}"
  local topic="${3:-grades}"
  local sender="${4:-Phone}"
  local token="${5:-tok-phone}"
  [ -n "$url" ] || die "usage: $0 publish <http|grpc> <broker-url> [topic] [sender] [token]"
  ensure_bins
  if [ "$proto" = "http" ]; then
    case "$url" in http://*|https://*) ;; *) url="http://$url" ;; esac
    exec "$BIN/lab4-http-publisher$EXE" "$url" "$topic" "$sender" "$token"
  else
    url="${url#http://}"; url="${url#https://}"
    exec "$BIN/lab4-grpc-publisher$EXE" "$url" "$topic" "$sender" "$token"
  fi
}

cmd_tunnel() {
  local proto="${1:-http}"
  local port
  if [ "$proto" = "grpc" ]; then port="$GRPC_PORT"; else port="$HTTP_PORT"; fi
  need_cmd ssh
  say "Starting a Pinggy TCP relay for $proto port $port."
  say "Wait for the tcp://... line, then use that host:port from the other device."
  say "Press Ctrl+C to stop the relay."
  exec ssh -T -o StrictHostKeyChecking=accept-new -o ServerAliveInterval=20 \
    -p 443 -R0:localhost:"$port" tcp@a.pinggy.io
}

cmd_stop() {
  stop_lab_processes
}

cmd_status() {
  say "Lab 4 processes:"
  ps -eo pid=,args= 2>/dev/null | awk -v b="$BIN/lab4-" 'index($0,b) && $2 !~ /awk|grep/ {print "  " $0}' || true
  say ""
  say "Listeners (if ss is available):"
  (ss -ltn 2>/dev/null || netstat -ltn 2>/dev/null || true) | grep -E ":($HTTP_PORT|$GRPC_PORT)([^0-9]|$)" || say "  none on $HTTP_PORT/$GRPC_PORT"
}

menu() {
  while true; do
    say ""
    info "Lab 4 — Message Broker manual runner"
    say "  1) Guided HTTP demo (all tasks, several topics, resume)"
    say "  2) Guided gRPC demo (all tasks, several topics, resume)"
    say "  3) Guided both demos"
    say "  4) Start HTTP broker (foreground)"
    say "  5) Start gRPC broker (foreground)"
    say "  6) Start a subscriber (one or more topics, optional name or account token)"
    say "  7) Start a publisher"
    say "  8) Check setup"
    say "  9) Stop Lab 4 processes"
    say " 10) Start a cross-device Pinggy relay"
    say " 11) Show status"
    say "  0) Exit"
    printf 'Choose: '
    read -r choice || return 0
    case "$choice" in
      1) demo http ;;
      2) demo grpc ;;
      3) demo http; demo grpc ;;
      4) cmd_broker http ;;
      5) cmd_broker grpc ;;
      6)
        printf 'Protocol [http/grpc] (http): '; read -r proto; proto=${proto:-http}
        if [ "$proto" = grpc ]; then printf 'Broker host:port (127.0.0.1:%s): ' "$GRPC_PORT"; else printf 'Broker URL (http://127.0.0.1:%s): ' "$HTTP_PORT"; fi
        read -r url
        printf 'Topics, separated by commas (grades): '; read -r topic; topic=${topic:-grades}
        printf 'Name, to receive what you missed while away (empty = none): '; read -r name
        printf 'Account token, if the broker keeps your position (empty = none): '; read -r token
        if [ "$proto" = grpc ]; then cmd_subscribe grpc "${url:-127.0.0.1:$GRPC_PORT}" "$topic" "$name" "$token"; else cmd_subscribe http "${url:-http://127.0.0.1:$HTTP_PORT}" "$topic" "$name" "$token"; fi ;;
      7)
        printf 'Protocol [http/grpc] (http): '; read -r proto; proto=${proto:-http}
        if [ "$proto" = grpc ]; then printf 'Broker host:port (127.0.0.1:%s): ' "$GRPC_PORT"; else printf 'Broker URL (http://127.0.0.1:%s): ' "$HTTP_PORT"; fi
        read -r url
        printf 'Topic (grades): '; read -r topic; topic=${topic:-grades}
        printf 'Sender (Phone): '; read -r sender; sender=${sender:-Phone}
        printf 'Token (tok-phone): '; read -r token; token=${token:-tok-phone}
        if [ "$proto" = grpc ]; then cmd_publish grpc "${url:-127.0.0.1:$GRPC_PORT}" "$topic" "$sender" "$token"; else cmd_publish http "${url:-http://127.0.0.1:$HTTP_PORT}" "$topic" "$sender" "$token"; fi ;;
      8) cmd_check ;;
      9) cmd_stop ;;
      10)
        printf 'Protocol [http/grpc] (http): '; read -r proto; proto=${proto:-http}
        cmd_tunnel "$proto" ;;
      11) cmd_status ;;
      0) return 0 ;;
      *) say "Unknown choice." ;;
    esac
  done
}

main() {
  local cmd="${1:-menu}"
  shift || true
  case "$cmd" in
    demo)
      ensure_bins
      local proto="${1:-both}"
      case "$proto" in
        http) demo http ;;
        grpc) demo grpc ;;
        both) demo http; demo grpc ;;
        *) die "usage: $0 demo [http|grpc|both]" ;;
      esac
      if [ "$FAILS" -ne 0 ]; then exit 1; fi
      ;;
    broker) cmd_broker "$@" ;;
    admin) cmd_admin "$@" ;;
    subscribe|subscriber|sub) cmd_subscribe "$@" ;;
    publish|pub) cmd_publish "$@" ;;
    tunnel) cmd_tunnel "$@" ;;
    check) cmd_check ;;
    build) cmd_build ;;
    stop) cmd_stop ;;
    status) cmd_status ;;
    menu|"") menu ;;
    -h|--help|help)
      awk 'NR > 1 && /^#/ { sub(/^# ?/, ""); print; next } NR > 1 { exit }' "$0"
      ;;
    *) die "unknown command: $cmd (try: $0 help)" ;;
  esac
}

main "$@"
