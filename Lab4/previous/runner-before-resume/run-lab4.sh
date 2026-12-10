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
# Quick start (runs a complete local demo and prints PASS/FAIL):
#   ./run-lab4.sh demo http
#   ./run-lab4.sh demo grpc
#   ./run-lab4.sh demo both
#
# Individual roles (open 3 terminals):
#   ./run-lab4.sh broker http
#   ./run-lab4.sh subscribe http http://127.0.0.1:8080 grades
#   ./run-lab4.sh publish http http://127.0.0.1:8080 grades Phone tok-phone
#
# On the Windows PC use run-lab4.ps1 instead.

set -u

REPO="${LAB4_REPO:-$HOME/NP-Labs}"
BIN="${LAB4_BIN:-$REPO/dist/linux-arm64}"
WORK="${LAB4_WORK:-$HOME/lab4-manual}"
HTTP_PORT="${LAB4_HTTP_PORT:-8080}"
GRPC_PORT="${LAB4_GRPC_PORT:-5000}"
DEMO_HTTP_PORT="${LAB4_DEMO_HTTP_PORT:-18080}"
DEMO_GRPC_PORT="${LAB4_DEMO_GRPC_PORT:-15000}"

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

ensure_bins() {
  local missing=0
  for p in http-broker http-publisher http-subscriber grpc-broker grpc-publisher grpc-subscriber; do
    [ -x "$BIN/lab4-$p" ] || missing=1
  done
  if [ "$missing" -eq 0 ]; then
    return 0
  fi
  info "Lab 4 binaries not found in $BIN; building them with Go..."
  need_cmd go
  mkdir -p "$BIN"
  (
    cd "$REPO/Lab4/part1-http/go" || exit 1
    CGO_ENABLED=0 go build -o "$BIN/lab4-http-broker" ./broker
    CGO_ENABLED=0 go build -o "$BIN/lab4-http-publisher" ./publisher
    CGO_ENABLED=0 go build -o "$BIN/lab4-http-subscriber" ./subscriber
    cd "$REPO/Lab4/part2-grpc/go" || exit 1
    CGO_ENABLED=0 go build -o "$BIN/lab4-grpc-broker" ./broker
    CGO_ENABLED=0 go build -o "$BIN/lab4-grpc-publisher" ./publisher
    CGO_ENABLED=0 go build -o "$BIN/lab4-grpc-subscriber" ./subscriber
  ) || die "Go build failed"
  chmod +x "$BIN"/lab4-*
}

write_tokens() {
  local dir="$1"
  mkdir -p "$dir"
  cat > "$dir/tokens.txt" <<'EOF'
tok-teacher teacher grades,news
tok-phone phone grades
tok-cs cs csharpcheck
EOF
}

stop_pid() {
  local pid="${1:-}"
  [ -n "$pid" ] && kill "$pid" 2>/dev/null || true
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

json_count() {
  python3 - "$1" <<'PY'
import json, sys
try:
    d = json.load(open(sys.argv[1]))
    print(len(d))
except Exception:
    print(0)
PY
}

json_last_id() {
  python3 - "$1" <<'PY'
import json, sys
try:
    d = json.load(open(sys.argv[1]))
    print(d[-1]["id"] if d else 0)
except Exception:
    print(0)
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

wait_http() {
  local port="$1" i
  for i in $(seq 1 60); do
    if curl -sS --max-time 1 "http://127.0.0.1:$port/topics" >/dev/null 2>&1; then return 0; fi
    sleep 0.1
  done
  die "HTTP broker did not start on port $port"
}

http_post() {
  local port="$1" topic="$2" token="$3" body="$4"
  local args=(-sS -o /dev/null -w '%{http_code}' -X POST
              -H 'Content-Type: application/json' --data "$body")
  [ -n "$token" ] && args+=(-H "Authorization: Bearer $token")
  curl "${args[@]}" "http://127.0.0.1:$port/topics/$topic/messages" 2>/dev/null || true
}

start_http_broker() {
  local dir="$1" port="$2" log="$3"
  "$BIN/lab4-http-broker" -addr "127.0.0.1:$port" -data "$dir/data" -tokens "$dir/tokens.txt" \
    >"$log" 2>&1 &
  BROKER_PID=$!
  PIDS+=("$BROKER_PID")
}

start_http_subscriber() {
  local dir="$1" port="$2" log="$3"
  "$BIN/lab4-http-subscriber" "http://127.0.0.1:$port" grades >"$log" 2>&1 &
  SUB_PID=$!
  PIDS+=("$SUB_PID")
}

start_grpc_broker() {
  local dir="$1" port="$2" log="$3"
  "$BIN/lab4-grpc-broker" -addr "127.0.0.1:$port" -data "$dir/data" -tokens "$dir/tokens.txt" \
    >"$log" 2>&1 &
  BROKER_PID=$!
  PIDS+=("$BROKER_PID")
}

start_grpc_subscriber() {
  local dir="$1" port="$2" log="$3"
  "$BIN/lab4-grpc-subscriber" "127.0.0.1:$port" grades >"$log" 2>&1 &
  SUB_PID=$!
  PIDS+=("$SUB_PID")
}

demo_http() {
  local dir="$WORK/http-demo-$(date +%H%M%S)"
  local port="$DEMO_HTTP_PORT"
  mkdir -p "$dir"
  write_tokens "$dir"
  info "=== HTTP demo on port $port ==="
  info "work dir: $dir"

  start_http_broker "$dir" "$port" "$dir/broker.log"
  wait_http "$port"
  start_http_subscriber "$dir" "$port" "$dir/sub1.log"
  sleep 1

  {
    echo "hello from the HTTP publisher 1"
    echo "hello from the HTTP publisher 2"
    echo "hello from the HTTP publisher 3"
  } | "$BIN/lab4-http-publisher" "http://127.0.0.1:$port" grades Phone tok-phone \
      >"$dir/pub1.log" 2>&1
  sleep 1

  local sub_count
  sub_count=$(grep -c '^\[' "$dir/sub1.log" 2>/dev/null || true)
  assert_eq "$sub_count" "3" "HTTP Task 1: subscriber received 3 messages"

  local no badtok wrong valid
  no=$(http_post "$port" grades "" '{"sender":"x","body":"no token"}')
  badtok=$(http_post "$port" grades "tok-bogus" '{"sender":"x","body":"bad token"}')
  wrong=$(http_post "$port" news "tok-phone" '{"sender":"x","body":"wrong topic"}')
  valid=$(http_post "$port" grades "tok-phone" '{"sender":"x","body":"valid"}')
  assert_eq "$no" "401" "HTTP Task 3: no token"
  assert_eq "$badtok" "401" "HTTP Task 3: unknown token"
  assert_eq "$wrong" "403" "HTTP Task 3: wrong topic"
  assert_eq "$valid" "202" "HTTP Task 3: allowed token"

  stop_pid "$SUB_PID"
  local before_count
  before_count=$(json_count "$dir/data/grades/messages.json")
  assert_eq "$before_count" "4" "HTTP Task 2: 4 messages persisted before restart"

  stop_pid "$BROKER_PID"
  start_http_broker "$dir" "$port" "$dir/broker-restart.log"
  wait_http "$port"
  start_http_subscriber "$dir" "$port" "$dir/sub2.log"
  sleep 1
  echo "after restart" | "$BIN/lab4-http-publisher" "http://127.0.0.1:$port" grades Phone tok-phone \
      >"$dir/pub2.log" 2>&1
  sleep 1
  local after_count last_id
  after_count=$(json_count "$dir/data/grades/messages.json")
  last_id=$(json_last_id "$dir/data/grades/messages.json")
  assert_eq "$after_count" "5" "HTTP Task 2: 5 messages persisted after restart"
  assert_eq "$last_id" "5" "HTTP Task 2: next id is 5"

  say ""
  info "--- subscriber (before restart) ---"; cat "$dir/sub1.log"
  info "--- publisher ---"; cat "$dir/pub1.log"
  info "--- subscriber (after restart) ---"; cat "$dir/sub2.log"
  info "--- auth ---"
  say "no-token=$no bad-token=$badtok wrong-topic=$wrong allowed=$valid"
  info "logs: $dir"

  stop_pid "$SUB_PID"
  stop_pid "$BROKER_PID"
  [ "$FAILS" -eq 0 ] && info "HTTP demo finished: all checks passed." || info "HTTP demo finished with failures."
}

demo_grpc() {
  local dir="$WORK/grpc-demo-$(date +%H%M%S)"
  local port="$DEMO_GRPC_PORT"
  mkdir -p "$dir"
  write_tokens "$dir"
  info "=== gRPC demo on port $port ==="
  info "work dir: $dir"

  start_grpc_broker "$dir" "$port" "$dir/broker.log"
  sleep 1
  start_grpc_subscriber "$dir" "$port" "$dir/sub1.log"
  sleep 1

  {
    echo "hello from the gRPC publisher 1"
    echo "hello from the gRPC publisher 2"
    echo "hello from the gRPC publisher 3"
  } | "$BIN/lab4-grpc-publisher" "127.0.0.1:$port" grades Phone tok-phone \
      >"$dir/pub1.log" 2>&1
  sleep 1

  local sub_count
  sub_count=$(grep -c '^\[' "$dir/sub1.log" 2>/dev/null || true)
  assert_eq "$sub_count" "3" "gRPC Task 1: subscriber received 3 messages"

  local no badtok wrong valid
  no=$(printf 'x\n' | "$BIN/lab4-grpc-publisher" "127.0.0.1:$port" grades Phone 2>&1 || true)
  badtok=$(printf 'x\n' | "$BIN/lab4-grpc-publisher" "127.0.0.1:$port" grades Phone tok-bogus 2>&1 || true)
  wrong=$(printf 'x\n' | "$BIN/lab4-grpc-publisher" "127.0.0.1:$port" news Phone tok-phone 2>&1 || true)
  valid=$(printf 'valid\n' | "$BIN/lab4-grpc-publisher" "127.0.0.1:$port" grades Phone tok-phone 2>&1 || true)
  assert_contains "$no" "Unauthenticated" "gRPC Task 3: no token"
  assert_contains "$badtok" "Unauthenticated" "gRPC Task 3: unknown token"
  assert_contains "$wrong" "PermissionDenied" "gRPC Task 3: wrong topic"
  assert_contains "$valid" "Published id=4" "gRPC Task 3: allowed token"

  stop_pid "$SUB_PID"
  local before_count
  before_count=$(json_count "$dir/data/grades/messages.json")
  assert_eq "$before_count" "4" "gRPC Task 2: 4 messages persisted before restart"

  stop_pid "$BROKER_PID"
  start_grpc_broker "$dir" "$port" "$dir/broker-restart.log"
  sleep 1
  start_grpc_subscriber "$dir" "$port" "$dir/sub2.log"
  sleep 1
  echo "after restart" | "$BIN/lab4-grpc-publisher" "127.0.0.1:$port" grades Phone tok-phone \
      >"$dir/pub2.log" 2>&1
  sleep 1
  local after_count last_id
  after_count=$(json_count "$dir/data/grades/messages.json")
  last_id=$(json_last_id "$dir/data/grades/messages.json")
  assert_eq "$after_count" "5" "gRPC Task 2: 5 messages persisted after restart"
  assert_eq "$last_id" "5" "gRPC Task 2: next id is 5"

  say ""
  info "--- subscriber (before restart) ---"; cat "$dir/sub1.log"
  info "--- publisher ---"; cat "$dir/pub1.log"
  info "--- subscriber (after restart) ---"; cat "$dir/sub2.log"
  info "--- auth ---"
  say "no-token: $(echo "$no" | tail -1)"
  say "bad-token: $(echo "$badtok" | tail -1)"
  say "wrong-topic: $(echo "$wrong" | tail -1)"
  say "allowed: $(echo "$valid" | tail -1)"
  info "logs: $dir"

  stop_pid "$SUB_PID"
  stop_pid "$BROKER_PID"
  [ "$FAILS" -eq 0 ] && info "gRPC demo finished: all checks passed." || info "gRPC demo finished with failures."
}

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
  local missing=0
  for p in http-broker http-publisher http-subscriber grpc-broker grpc-publisher grpc-subscriber; do
    if [ -x "$BIN/lab4-$p" ]; then say "  ok  $BIN/lab4-$p"; else say "  MISSING  $BIN/lab4-$p"; missing=1; fi
  done
  if [ "$missing" -eq 0 ]; then
    ok "All six Lab 4 binaries are present."
  else
    bad "Some binaries are missing; run: $0 build"
  fi
}

cmd_build() {
  ensure_bins
  ok "Lab 4 binaries built in $BIN"
}

cmd_broker() {
  local proto="${1:-http}"
  local default_addr
  if [ "$proto" = "grpc" ]; then default_addr="0.0.0.0:$GRPC_PORT"; else default_addr="0.0.0.0:$HTTP_PORT"; fi
  local addr="${2:-$default_addr}"
  local dir="${3:-$WORK/$proto-broker}"
  ensure_bins
  write_tokens "$dir"
  mkdir -p "$dir"
  say "Broker: $proto on $addr"
  say "Data:   $dir/data"
  say "Tokens: $dir/tokens.txt"
  say "Local clients: http://127.0.0.1:${addr##*:} (HTTP) or 127.0.0.1:${addr##*:} (gRPC)"
  say "Press Ctrl+C to stop."
  if [ "$proto" = "http" ]; then
    exec "$BIN/lab4-http-broker" -addr "$addr" -data "$dir/data" -tokens "$dir/tokens.txt"
  else
    exec "$BIN/lab4-grpc-broker" -addr "$addr" -data "$dir/data" -tokens "$dir/tokens.txt"
  fi
}

cmd_subscribe() {
  local proto="${1:-http}"
  local url="${2:-}"
  local topic="${3:-grades}"
  [ -n "$url" ] || die "usage: $0 subscribe <http|grpc> <broker-url> [topic]"
  ensure_bins
  if [ "$proto" = "http" ]; then
    case "$url" in http://*|https://*) ;; *) url="http://$url" ;; esac
    exec "$BIN/lab4-http-subscriber" "$url" "$topic"
  else
    url="${url#http://}"; url="${url#https://}"
    exec "$BIN/lab4-grpc-subscriber" "$url" "$topic"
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
    exec "$BIN/lab4-http-publisher" "$url" "$topic" "$sender" "$token"
  else
    url="${url#http://}"; url="${url#https://}"
    exec "$BIN/lab4-grpc-publisher" "$url" "$topic" "$sender" "$token"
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
  (ss -ltn 2>/dev/null || netstat -ltn 2>/dev/null || true) | grep -E ":($HTTP_PORT|$GRPC_PORT)\b" || say "  none on $HTTP_PORT/$GRPC_PORT"
}

menu() {
  while true; do
    say ""
    info "Lab 4 — Message Broker manual runner"
    say "  1) Guided HTTP demo (all three tasks)"
    say "  2) Guided gRPC demo (all three tasks)"
    say "  3) Guided both demos"
    say "  4) Start HTTP broker (foreground)"
    say "  5) Start gRPC broker (foreground)"
    say "  6) Start a subscriber"
    say "  7) Start a publisher"
    say "  8) Check setup"
    say "  9) Stop Lab 4 processes"
    say " 10) Start a cross-device Pinggy relay"
    say " 11) Show status"
    say "  0) Exit"
    printf 'Choose: '
    read -r choice || return 0
    case "$choice" in
      1) demo_http ;;
      2) demo_grpc ;;
      3) demo_http; demo_grpc ;;
      4) cmd_broker http ;;
      5) cmd_broker grpc ;;
      6)
        printf 'Protocol [http/grpc] (http): '; read -r proto; proto=${proto:-http}
        if [ "$proto" = grpc ]; then printf 'Broker host:port (127.0.0.1:%s): ' "$GRPC_PORT"; else printf 'Broker URL (http://127.0.0.1:%s): ' "$HTTP_PORT"; fi
        read -r url
        printf 'Topic (grades): '; read -r topic; topic=${topic:-grades}
        if [ "$proto" = grpc ]; then cmd_subscribe grpc "${url:-127.0.0.1:$GRPC_PORT}" "$topic"; else cmd_subscribe http "${url:-http://127.0.0.1:$HTTP_PORT}" "$topic"; fi ;;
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
        http) demo_http ;;
        grpc) demo_grpc ;;
        both) demo_http; demo_grpc ;;
        *) die "usage: $0 demo [http|grpc|both]" ;;
      esac
      if [ "$FAILS" -ne 0 ]; then exit 1; fi
      ;;
    broker) cmd_broker "$@" ;;
    subscribe|subscriber|sub) cmd_subscribe "$@" ;;
    publish|pub) cmd_publish "$@" ;;
    tunnel) cmd_tunnel "$@" ;;
    check) cmd_check ;;
    build) cmd_build ;;
    stop) cmd_stop ;;
    status) cmd_status ;;
    menu|"") menu ;;
    -h|--help|help)
      sed -n '2,40p' "$0" | sed 's/^# \{0,1\}//'
      ;;
    *) die "unknown command: $cmd (try: $0 help)" ;;
  esac
}

main "$@"
