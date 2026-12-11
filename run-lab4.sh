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
#   ./run-lab4.sh publish http http://127.0.0.1:8080 grades Phone phone_Phn7kR2wZa3B
#
<<<<<<< Updated upstream
# On the Windows PC use run-lab4.ps1 instead.
=======
# A subscriber can follow several topics, and a named subscriber also receives the
# messages it missed while it was away:
#   ./run-lab4.sh subscribe http http://127.0.0.1:8080 grades,news
#   ./run-lab4.sh subscribe http http://127.0.0.1:8080 grades,news phone
#
# Subscriber accounts and administration (optional, beyond the assignment): the broker can
# keep a subscriber's position, and the brokers' tokens and accounts can be edited while
# they run. The commands are those of "broker admin" (see RUN-LAB4.md):
#   ./run-lab4.sh topic http          new topic, with its publisher, token and user (menu option 12)
#   ./run-lab4.sh admin http publishers list                 (the ids of the publishers)
#   ./run-lab4.sh admin http publishers add grades,news      (prints the new token and its id, once)
#   ./run-lab4.sh admin http subscribers add grades,news     (prints the account's token and id, once)
#   ./run-lab4.sh subscribe http http://127.0.0.1:8080 grades,news - <account token>   (or '*' for every topic)
#
# Other commands: check, build (always rebuilds), stop, status, tunnel.
#
# On Windows use run-lab4.cmd or run-lab4.ps1 (PowerShell) instead.
>>>>>>> Stashed changes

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
<<<<<<< Updated upstream
  local dir="$1"
  mkdir -p "$dir"
  cat > "$dir/tokens.txt" <<'EOF'
tok-teacher teacher grades,news
tok-phone phone grades
tok-cs cs csharpcheck
=======
  local file="$1"
  [ -e "$file" ] && return 0
  mkdir -p "$(dirname "$file")"
  cat > "$file" <<'EOF'
teacher_Tch9xQ2mLpR4 grades,news,sports,alerts
phone_Phn7kR2wZa3B grades
cs_Cs5rT8vNq2Wx csharpcheck
>>>>>>> Stashed changes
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
<<<<<<< Updated upstream
    echo "hello from the HTTP publisher 1"
    echo "hello from the HTTP publisher 2"
    echo "hello from the HTTP publisher 3"
  } | "$BIN/lab4-http-publisher" "http://127.0.0.1:$port" grades Phone tok-phone \
      >"$dir/pub1.log" 2>&1
=======
    echo "hello from the $label publisher 1"
    echo "hello from the $label publisher 2"
    echo "hello from the $label publisher 3"
  } | "$BIN/lab4-$proto-publisher$EXE" "$addr" grades Phone phone_Phn7kR2wZa3B >"$dir/pub1.log" 2>&1
>>>>>>> Stashed changes
  sleep 1

  local sub_count
  sub_count=$(grep -c '^\[' "$dir/sub1.log" 2>/dev/null || true)
  assert_eq "$sub_count" "3" "HTTP Task 1: subscriber received 3 messages"

  local no badtok wrong valid
<<<<<<< Updated upstream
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
=======
  no=$(publish_one "$proto" "$port" grades "" "no token")
  badtok=$(publish_one "$proto" "$port" grades tok-bogus "bad token")
  wrong=$(publish_one "$proto" "$port" news phone_Phn7kR2wZa3B "wrong topic")
  valid=$(publish_one "$proto" "$port" grades phone_Phn7kR2wZa3B "valid")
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
  local live1 live2 live3 live_id
  live1=$(publish_one "$proto" "$port" news tok-live-0001 "live 1")
  live_id=$("$BIN/lab4-$proto-broker$EXE" admin -tokens "$dir/tokens.txt" publishers add news tok-live-0001 | sed -n 's/^Added publisher \(id-[0-9a-f]*\).*/\1/p')
  live2=$(publish_one "$proto" "$port" news tok-live-0001 "live 2")
  "$BIN/lab4-$proto-broker$EXE" admin -tokens "$dir/tokens.txt" publishers remove "$live_id" >/dev/null
  live3=$(publish_one "$proto" "$port" news tok-live-0001 "live 3")
  if accepted "$proto" "$live1"; then bad "$label tokens.txt: unknown token before the edit (was accepted)"; else ok "$label tokens.txt: token not in the file is refused"; fi
  if accepted "$proto" "$live2"; then ok "$label tokens.txt: token added to the file works at once, no restart"; else bad "$label tokens.txt: added token still refused"; fi
  if accepted "$proto" "$live3"; then bad "$label tokens.txt: removed token still works"; else ok "$label tokens.txt: token removed from the file is refused at once"; fi
>>>>>>> Stashed changes

  stop_pid "$BROKER_PID"
  start_http_broker "$dir" "$port" "$dir/broker-restart.log"
  wait_http "$port"
  start_http_subscriber "$dir" "$port" "$dir/sub2.log"
  sleep 1
<<<<<<< Updated upstream
  echo "after restart" | "$BIN/lab4-http-publisher" "http://127.0.0.1:$port" grades Phone tok-phone \
      >"$dir/pub2.log" 2>&1
  sleep 1
  local after_count last_id
  after_count=$(json_count "$dir/data/grades/messages.json")
  last_id=$(json_last_id "$dir/data/grades/messages.json")
  assert_eq "$after_count" "5" "HTTP Task 2: 5 messages persisted after restart"
  assert_eq "$last_id" "5" "HTTP Task 2: next id is 5"
=======
  publish_one "$proto" "$port" news teacher_Tch9xQ2mLpR4 "multi-news" >/dev/null
  publish_one "$proto" "$port" sports teacher_Tch9xQ2mLpR4 "multi-sports" >/dev/null
  sleep 1
  stop_pid "$SUB_PID"
  local subm
  subm=$(cat "$dir/subm.log")
  # the sender is shown by its id (the lines hold no names)
  assert_eq "$(grep -cE '^\[news\] id-[0-9a-f]{16}: multi-news' "$dir/subm.log" || true)" "1" "$label several topics: one subscriber got the news message"
  assert_eq "$(grep -cE '^\[sports\] id-[0-9a-f]{16}: multi-sports' "$dir/subm.log" || true)" "1" "$label several topics: the same subscriber got the sports message"

  # an account (extension beyond the assignment): the broker keeps the position, so a session
  # without a state file also catches up. The admin command creates the account.
  local adm=("$BIN/lab4-$proto-broker$EXE" admin -tokens "$dir/tokens.txt" -subscribers "$dir/subscribers.txt" -data "$dir/data")
  "${adm[@]}" subscribers add sports sub-demo-token-0001 >"$dir/admin.log" 2>&1
  local demo_id
  demo_id=$(sed -n 's/^Added account \(id-[0-9a-f]*\).*/\1/p' "$dir/admin.log")
  assert_contains "$("${adm[@]}" subscribers list 2>&1)" "${demo_id:-no-id}" "$label accounts: the admin command created the account"
  start_sub "$proto" "$dir" "$port" "$dir/acc1.log" sports - sub-demo-token-0001
  wait_log "$dir/acc1.log" "resuming" 5 || true
  stop_pid "$SUB_PID"
  publish_one "$proto" "$port" sports teacher_Tch9xQ2mLpR4 "account 1 (session away)" >/dev/null
  publish_one "$proto" "$port" sports teacher_Tch9xQ2mLpR4 "account 2 (session away)" >/dev/null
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
  publish_one "$proto" "$port" alerts teacher_Tch9xQ2mLpR4 "alert 1 (subscriber away)" >/dev/null
  publish_one "$proto" "$port" alerts teacher_Tch9xQ2mLpR4 "alert 2 (subscriber away)" >/dev/null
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
  publish_one "$proto" "$port" alerts teacher_Tch9xQ2mLpR4 "alert 3 (broker restarts)" >/dev/null

  # Task 2: persistence. kill -9 gives the broker no chance to save on exit.
  local count last
  read -r count last <<<"$(topic_stat "$dir" grades)"
  assert_eq "$count" "4" "$label Task 2: 4 messages saved on disk before the crash"
  info "Crashing the broker with kill -9 ..."
  crash_pid "$BROKER_PID"
  start_broker "$proto" "$dir" "$port" "$dir/broker-restart.log"
  start_sub "$proto" "$dir" "$port" "$dir/sub2.log" grades
  sleep 1
  echo "after restart" | "$BIN/lab4-$proto-publisher$EXE" "$addr" grades Phone phone_Phn7kR2wZa3B >"$dir/pub2.log" 2>&1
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
>>>>>>> Stashed changes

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
<<<<<<< Updated upstream
=======
  local tokens="${TOKENS:-$dir/tokens.txt}"
  local open_reg=false
  if [ "$2" = "open-registration" ] || [ "$3" = "open-registration" ]; then
    open_reg=true
    addr="${default_addr}"
    dir="${WORK}/${proto}-broker"
  fi
>>>>>>> Stashed changes
  ensure_bins
  write_tokens "$dir"
  mkdir -p "$dir"
  say "Broker: $proto on $addr"
  say "Data:   $dir/data"
  say "Tokens: $dir/tokens.txt"
  say "Local clients: http://127.0.0.1:${addr##*:} (HTTP) or 127.0.0.1:${addr##*:} (gRPC)"
  if [ "$open_reg" = true ]; then
    say "Interactive endpoints: ENABLED (-open-registration)"
  fi
  say "Press Ctrl+C to stop."
  if [ "$proto" = "http" ]; then
<<<<<<< Updated upstream
    exec "$BIN/lab4-http-broker" -addr "$addr" -data "$dir/data" -tokens "$dir/tokens.txt"
  else
    exec "$BIN/lab4-grpc-broker" -addr "$addr" -data "$dir/data" -tokens "$dir/tokens.txt"
  fi
}

=======
    if [ "$open_reg" = true ]; then
      exec "$BIN/lab4-http-broker$EXE" -addr "$addr" -data "$dir/data" -tokens "$tokens" -subscribers "$dir/subscribers.txt" -open-registration
    else
      exec "$BIN/lab4-http-broker$EXE" -addr "$addr" -data "$dir/data" -tokens "$tokens" -subscribers "$dir/subscribers.txt"
    fi
  else
    if [ "$open_reg" = true ]; then
      exec "$BIN/lab4-grpc-broker$EXE" -addr "$addr" -data "$dir/data" -tokens "$tokens" -subscribers "$dir/subscribers.txt" -open-registration
    else
      exec "$BIN/lab4-grpc-broker$EXE" -addr "$addr" -data "$dir/data" -tokens "$tokens" -subscribers "$dir/subscribers.txt"
    fi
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

# ---------------------------------------------------------------- new topic

# ask <variable> <prompt> <pattern> <rule>: asks until the answer matches; Enter alone gives "".
ask() {
  local answer
  while true; do
    printf '%s: ' "$2"
    IFS= read -r answer || answer=""
    answer="${answer%$'\r'}"
    if [ -z "$answer" ] || [[ "$answer" =~ $3 ]]; then printf -v "$1" '%s' "$answer"; return 0; fi
    say "$4"
  done
}
ask_token() { ask "$1" "Token for $2 (empty = make one)" '^[A-Za-z0-9._~+/=-]{8,128}$' "A token is 8 to 128 characters (letters, digits and . _ ~ + / = -), without spaces."; }
ask_yes() {
  local a
  printf '%s [y/N]: ' "$1"
  IFS= read -r a || a=""
  case "${a%$'\r'}" in y|Y|yes|Yes|YES) return 0 ;; *) return 1 ;; esac
}

# "broker admin ..." on the files of the broker folder that cmd_topic works on.
topic_admin() {
  "$BIN/lab4-$TOPIC_PROTO-broker$EXE" admin -tokens "$TOPIC_TOKENS" -subscribers "$TOPIC_DIR/subscribers.txt" -data "$TOPIC_DIR/data" "$@"
}

# listed <output of "... list"> <name>: true when there is a row for the name.
listed() { printf '%s\n' "$1" | awk -v n="$2" 'NR > 1 && $1 == n { found = 1 } END { exit !found }'; }

# set_entry <group> <ref> <topics> <token> <exists 0|1> <renew 0|1>: adds the topics to a publisher or
# an account. When it does not exist yet (exists 0) it is added and ref ("new") is not used. When it exists,
# ref is its id: the topics are granted to it, and with renew 1 it gets a new token, which gives it a new id.
# Prints "<id> <token>"; the token is empty when an existing entry keeps its token.
set_entry() {
  local group="$1" ref="$2" topics="$3" token="$4" exists="$5" renew="$6" out id made
  if [ "$exists" = 1 ]; then
    out="$(topic_admin "$group" grant "$ref" "$topics")" || { printf '%s\n' "$out" >&2; return 1; }
    if [ "$renew" != 1 ]; then
      printf '%s \n' "$ref"
      return 0
    fi
    out="$(topic_admin "$group" rotate "$ref")" || { printf '%s\n' "$out" >&2; return 1; }
  else
    out="$(topic_admin "$group" add "$topics" ${token:+"$token"})" || { printf '%s\n' "$out" >&2; return 1; }
  fi
  id="$(printf '%s\n' "$out" | tr -d '\r' | grep -o 'id-[0-9a-f]\{16\}' | head -n 1)"
  made="$(printf '%s\n' "$out" | tr -d '\r' | awk -F': *' '/^Token:/ { print $2; exit }')"
  printf '%s %s\n' "${id:-$ref}" "${made:-$token}"
}

# topic [http|grpc]: one guided step for a new topic. It lets a publisher (with a token) publish
# to it and, if wanted, makes an account (with a token) that reads it. It edits the same files as
# the broker that this runner starts, so a running broker uses them at once. The files hold no
# names: a publisher or an account is named by its id, which "publishers list" shows.
# All questions come first: cancelling changes nothing.
cmd_topic() {
  local proto="${1:-}"
  if [ -z "$proto" ]; then
    ask proto 'Protocol [http/grpc] (http)' '^(http|grpc)$' 'The protocol is http or grpc.'
    proto="${proto:-http}"
  fi
  case "$proto" in http|grpc) ;; *) die "usage: $0 topic [http|grpc]" ;; esac
  local TOPIC_PROTO="$proto"
  local TOPIC_DIR="$WORK/$proto-broker"
  local TOPIC_TOKENS="${TOKENS:-$TOPIC_DIR/tokens.txt}"
  ensure_bins
  mkdir -p "$TOPIC_DIR"
  ensure_config "$TOPIC_TOKENS" "$TOPIC_DIR/subscribers.txt"

  local id_pattern='^(new|id-[0-9a-f]{16})?$' id_rule="Type new, or an id such as id-0123456789abcdef (see the list)."
  local topic pub_ref user_ref list entry pub_id="" pub_token="" pub_exists=0 pub_renew=0 pub_topics
  local user_id="" user_token="" user_exists=0 user_renew=0
  ask topic 'New topic name (empty = cancel)' '^[A-Za-z0-9_-]{1,64}$' "Use 1 to 64 letters, digits, '-' or '_'."
  [ -n "$topic" ] || return 0
  ask pub_ref 'Publisher: new, or the id of one that exists (empty = cancel)' "$id_pattern" "$id_rule"
  [ -n "$pub_ref" ] || return 0
  if [ "$pub_ref" = new ]; then
    ask_token pub_token "the new publisher"
  else
    list="$(topic_admin publishers list)" || { say "$list"; return 1; }
    listed "$list" "$pub_ref" || { say "No publisher $pub_ref in the list."; return 1; }
    pub_exists=1
    say "$pub_ref already exists: the topic is added to it."
    ask_yes "Make a new token for $pub_ref (if you forgot it; the old one stops working)?" && pub_renew=1
  fi
  pub_topics="$topic"
  ask_yes "May this publisher also create other new topics just by publishing to them?" && pub_topics="$topic,*"

  ask user_ref 'Account: new, the id of one that exists, or empty for none' "$id_pattern" "$id_rule"
  if [ "$user_ref" = new ]; then
    ask_token user_token "the new account"
  elif [ -n "$user_ref" ]; then
    list="$(topic_admin subscribers list)" || { say "$list"; return 1; }
    listed "$list" "$user_ref" || { say "No account $user_ref in the list."; return 1; }
    user_exists=1
    say "$user_ref already exists: the topic is added to it."
    ask_yes "Make a new token for $user_ref (if you forgot it; the old one stops working)?" && user_renew=1
  fi

  entry="$(set_entry publishers "$pub_ref" "$pub_topics" "$pub_token" "$pub_exists" "$pub_renew")" || return 1
  read -r pub_id pub_token <<< "$entry"
  if [ -n "$user_ref" ]; then
    entry="$(set_entry subscribers "$user_ref" "$topic" "$user_token" "$user_exists" "$user_renew")" || return 1
    read -r user_id user_token <<< "$entry"
  fi

  local url="http://127.0.0.1:$HTTP_PORT"
  [ "$proto" = grpc ] && url="127.0.0.1:$GRPC_PORT"
  say ""
  info "Topic '$topic' is ready. A running $proto broker uses this at once, no restart."
  info "The topic itself appears with its first message."
  say "  Publisher: $pub_id   token: ${pub_token:-unchanged}"
  [ -n "$user_ref" ] && say "  Account:   $user_id   token: ${user_token:-unchanged}"
  say "  Copy new tokens now: the files keep only their hashes."
  if [ -n "$user_ref" ]; then
    say "Start the account first, in a second terminal:"
    say "  ./run-lab4.sh subscribe $proto $url $topic - ${user_token:-<its token>}"
  fi
  say "Publisher:"
  say "  ./run-lab4.sh publish $proto $url $topic $pub_id ${pub_token:-<its token>}"
  if [ -n "$pub_token" ] && ask_yes "Start this publisher here now (the broker must be running, option 4 or 5)?"; then
    cmd_publish "$proto" "$url" "$topic" "$pub_id" "$pub_token"
  fi
}

# subscribe <http|grpc> <broker-url> [topic[,topic...]] [name] [token]
>>>>>>> Stashed changes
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
  local token="${5:-phone_Phn7kR2wZa3B}"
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

# Interactive subscriber: starts subscriber with -interactive flag for slash commands
cmd_interactive_subscribe() {
  local proto url topic name token interactive
  printf 'Protocol [http/grpc] (http): '; read -r proto; proto=${proto:-http}
  if [ "$proto" = grpc ]; then printf 'Broker host:port (127.0.0.1:%s): ' "$GRPC_PORT"; else printf 'Broker URL (http://127.0.0.1:%s): ' "$HTTP_PORT"; fi
  read -r url
  printf 'Topics, separated by commas (grades): '; read -r topic; topic=${topic:-grades}
  printf 'Name (for state file) or - for none (empty = none): '; read -r name
  printf 'Account token, from: admin <http|grpc> subscribers add (empty = none): '; read -r token
  printf 'Start in interactive mode (-interactive)? [y/N]: '; read -r interactive; case "${interactive:-}" in y|Y|yes|Yes|YES) interactive=1 ;; *) interactive=0 ;; esac
  ensure_bins
  local args=()
  if [ -n "$token" ]; then args+=("${name:--}" "$token"); elif [ -n "$name" ]; then args+=("$name"); fi
  if [ "$interactive" = 1 ]; then args+=("-interactive"); fi
  say "Starting interactive subscriber. Slash commands: /sub <topic>, /unsub <topic>, /topics, /quit"
  if [ "$proto" = "http" ]; then
    case "$url" in http://*|https://*) ;; *) url="http://$url" ;; esac
    exec "$BIN/lab4-http-subscriber$EXE" "$url" "$topic" ${args[@]+"${args[@]}"}
  else
    url="${url#http://}"; url="${url#https://}"
    exec "$BIN/lab4-grpc-subscriber$EXE" "$url" "$topic" ${args[@]+"${args[@]}"}
  fi
}

# Interactive publisher: starts publisher with -interactive flag for slash commands
cmd_interactive_publish() {
  local proto url topic sender token interactive
  printf 'Protocol [http/grpc] (http): '; read -r proto; proto=${proto:-http}
  if [ "$proto" = grpc ]; then printf 'Broker host:port (127.0.0.1:%s): ' "$GRPC_PORT"; else printf 'Broker URL (http://127.0.0.1:%s): ' "$HTTP_PORT"; fi
  read -r url
  printf 'Topic (grades): '; read -r topic; topic=${topic:-grades}
  printf 'Sender (Phone): '; read -r sender; sender=${sender:-Phone}
  printf 'Token (phone_Phn7kR2wZa3B): '; read -r token; token=${token:-phone_Phn7kR2wZa3B}
  printf 'Start in interactive mode (-interactive)? [y/N]: '; read -r interactive; case "${interactive:-}" in y|Y|yes|Yes|YES) interactive=1 ;; *) interactive=0 ;; esac
  ensure_bins
  local args=("$topic" "$sender" "$token")
  if [ "$interactive" = 1 ]; then args+=("-interactive"); fi
  say "Starting interactive publisher. Slash commands: /enter <topic>, /leave <topic>, /use <topic>, /topics, /login <token>, /quit"
  if [ "$proto" = "http" ]; then
    case "$url" in http://*|https://*) ;; *) url="http://$url" ;; esac
    exec "$BIN/lab4-http-publisher$EXE" "$url" "${args[@]}"
  else
    url="${url#http://}"; url="${url#https://}"
    exec "$BIN/lab4-grpc-publisher$EXE" "$url" "${args[@]}"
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
    say " 12) New topic, with its publisher, token and user"
    say " 13) Start HTTP broker with -open-registration (interactive endpoints)"
    say " 14) Start gRPC broker with -open-registration (interactive endpoints)"
    say " 15) Start interactive subscriber (-interactive flag)"
    say " 16) Start interactive publisher (-interactive flag)"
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
        printf 'Token (phone_Phn7kR2wZa3B): '; read -r token; token=${token:-phone_Phn7kR2wZa3B}
        if [ "$proto" = grpc ]; then cmd_publish grpc "${url:-127.0.0.1:$GRPC_PORT}" "$topic" "$sender" "$token"; else cmd_publish http "${url:-http://127.0.0.1:$HTTP_PORT}" "$topic" "$sender" "$token"; fi ;;
      8) cmd_check ;;
      9) cmd_stop ;;
      10)
        printf 'Protocol [http/grpc] (http): '; read -r proto; proto=${proto:-http}
        cmd_tunnel "$proto" ;;
      11) cmd_status ;;
      12) cmd_topic ;;
      13) cmd_broker http open-registration ;;
      14) cmd_broker grpc open-registration ;;
      15) cmd_interactive_subscribe ;;
      16) cmd_interactive_publish ;;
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
<<<<<<< Updated upstream
=======
    admin) cmd_admin "$@" ;;
    topic) cmd_topic "$@" ;;
>>>>>>> Stashed changes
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
