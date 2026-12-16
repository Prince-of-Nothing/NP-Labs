#!/usr/bin/env bash
# Lab 4 runner for Linux, macOS and Git Bash: three commands, one for each program of the lab.
#
#   ./run-lab4.sh broker        the broker, in this window until Ctrl+C
#   ./run-lab4.sh subscriber    a prompt: /register or /login, then /subscribe "topic"
#   ./run-lab4.sh publisher     a prompt: /register or /login, then /create_topic, /publish, ...
#   ./run-lab4.sh               no command: in a terminal it asks step by step what to start, and again after
#                               each program ends (q quits). The same menu as run-lab4.ps1.
#
# In a terminal the broker asks for its protocol and port, unless -p and -a are given. The clients ask nothing:
# when no broker answers, the prompt still starts, and /port N at the prompt sets the port of the broker.
#
# The HTTP and the gRPC broker can share one folder (~/lab4-data by default): then they have the same accounts,
# topics and messages. The subscriber and the publisher find the broker that is running, HTTP or gRPC.
# "./run-lab4.sh <command> --help" lists the options. The first run of a command builds the program it needs
# into dist/: the clients need Go 1.26 or later, the broker needs the .NET SDK 10.

set -u

REPO="$(cd "$(dirname "$0")" && pwd)"

say() { printf '%s\n' "$*"; }
die() { printf 'ERROR %s\n' "$*" >&2; exit 1; }

usage() {
  cat <<'HELP'
Lab 4 runner: three commands.

  ./run-lab4.sh broker       [-p http|grpc] [-a HOST:PORT] [-d FOLDER]
  ./run-lab4.sh subscriber   [-b BROKER] [-p http|grpc]
  ./run-lab4.sh publisher    [-b BROKER] [-p http|grpc]

  ./run-lab4.sh               no command: in a terminal, a menu asks what to start, and again after each
                              program ends (q quits)
  ./run-lab4.sh <command> --help    the options of one command, with their defaults
HELP
}

help_broker() {
  cat <<'HELP'
broker: runs a Lab 4 broker in this window. Ctrl+C stops it.

  -p, --proto http|grpc   the protocol. In a terminal the runner asks for it when this option is missing
                          (default http).
  -a, --addr HOST:PORT    where the broker listens. In a terminal the runner asks for the port when this
                          option is missing (default 8080 for http, 5000 for grpc). The address is then
                          every address (0.0.0.0), so other computers can connect. Computers on the same
                          network find the broker by themselves. On Windows an HTTP broker reaches other
                          computers only after enable-lan-http.ps1 has run once as Administrator.
  -d, --data FOLDER       the broker's folder: the accounts, topics, subscriptions and messages (lab4.db),
                          and the sample files tokens.txt and subscribers.txt. The default is ~/lab4-data.
                          An http broker and a grpc broker on the same folder share everything.

On the first run the folder gets the sample files of the lab (Lab4/*.example.txt). tokens.txt is read
again at every publish, so it can be edited while the broker runs.
HELP
}

help_subscriber() {
  cat <<'HELP'
subscriber: a prompt for a subscriber. Ctrl+C, or /exit, stops it.

  -b, --broker BROKER     the broker's address: HOST:PORT, http://HOST:PORT or grpc://HOST:PORT. Without it the
                          program looks for a broker at localhost:8080 (http), then localhost:5000 (grpc), and
                          uses the first one that answers. If no broker runs on this computer, it looks for one
                          on the network (as the Lab 3 chat finds its peers) and uses the one it finds. If none
                          answers, the prompt still starts: set the port with /port N before logging in.
                          Give -b HOST:PORT for a broker on another computer.
  -p, --proto http|grpc   use this protocol only: with -b HOST:PORT, or at the default port

Start with /register "name" "password" (a new account) or /login "name" "password". Then:
  /subscribe "topic"      receive the messages of a topic. The messages missed since the last one
                          received come first, at the next login.
  /unsubscribe "topic"    stop receiving a topic
  /help                   the commands
HELP
}

help_publisher() {
  cat <<'HELP'
publisher: a prompt for a publisher. Ctrl+C, or /exit, stops it.

  -b, --broker BROKER     the broker's address: HOST:PORT, http://HOST:PORT or grpc://HOST:PORT. Without it the
                          program looks for a broker at localhost:8080 (http), then localhost:5000 (grpc), and
                          uses the first one that answers. If no broker runs on this computer, it looks for one
                          on the network (as the Lab 3 chat finds its peers) and uses the one it finds. If none
                          answers, the prompt still starts: set the port with /port N before logging in.
                          Give -b HOST:PORT for a broker on another computer.
  -p, --proto http|grpc   use this protocol only: with -b HOST:PORT, or at the default port

Start with /register "name" "password" (a new account) or /login "name" "password". Then:
  /create_topic "topic" "password"            make a topic (topics cannot be deleted)
  /authentificate_topic "topic" "password"    give the password of a topic, to publish to it
  /publish "topic" "message"                  publish one message
  /publish_focus "topic"                      every line typed is published to the topic until /exit,
                                              which then leaves focus mode
  /help                                       the commands
HELP
}

# detect_platform sets BIN (where the programs go) and EXE (".exe" on Windows).
detect_platform() {
  local os arch
  case "$(uname -s)" in
    Linux) os=linux ;;
    Darwin) os=darwin ;;
    MINGW*|MSYS*|CYGWIN*) os=windows ;;
    *) die "unsupported system: $(uname -s)" ;;
  esac
  case "$(uname -m)" in
    x86_64|amd64) arch=amd64 ;;
    arm64|aarch64) arch=arm64 ;;
    *) die "unsupported processor: $(uname -m)" ;;
  esac
  EXE=""
  [ "$os" = windows ] && EXE=".exe"
  BIN="$REPO/dist/$os-$arch"
}

# The broker is built per protocol (Lab4/part1-http or part2-grpc). The clients are built once, from
# Lab4/part2-grpc/go: they speak both protocols.
part_dir() {
  if [ "$1" = broker ] && [ "$PROTO" = http ]; then echo part1-http; else echo part2-grpc; fi
}
program_name() {
  if [ "$1" = broker ]; then echo "lab4-$PROTO-broker$EXE"; else echo "lab4-$1$EXE"; fi
}

# terminal_input: true when the runner can ask questions. stdin is a terminal or, on Git Bash (MSYS) and Cygwin,
# where a terminal window gives stdin as a pipe, the controlling terminal /dev/tty.
terminal_input() {
  [ -t 0 ] && return 0
  case "$(uname -s)" in
    MINGW*|MSYS*|CYGWIN*) (: </dev/tty) 2>/dev/null ;;
    *) return 1 ;;
  esac
}

# ask <question>: prints the question on the terminal and reads one line into ANSWER (empty for Enter). It returns
# 1 at the end of input (Ctrl-D).
ask() {
  printf '%s' "$1" >&2
  ANSWER=""
  if [ -t 0 ]; then
    IFS= read -r ANSWER || return 1
  else
    IFS= read -r ANSWER </dev/tty || return 1
  fi
}

# valid_port <text>: true for a number from 1 to 65535.
valid_port() {
  case "$1" in ''|*[!0-9]*) return 1 ;; esac
  [ "$1" -ge 1 ] && [ "$1" -le 65535 ]
}

# parse_options <command> options...: sets PROTO, ADDR, DATA and BROKER. --help prints the command's help.
# PROTO is empty for a client that is not told the protocol: it then uses the broker that answers.
parse_options() {
  COMMAND="$1"; shift
  PROTO=""; ADDR=""; DATA=""; BROKER=""; GIVEN_BROKER=""
  while [ $# -gt 0 ]; do
    case "$1" in
      -h|--help) "help_$COMMAND"; exit 0 ;;
      -p|--proto|-a|--addr|-d|--data|-b|--broker) ;;
      *) die "unknown option '$1' for $COMMAND (./run-lab4.sh $COMMAND --help lists the options)" ;;
    esac
    [ $# -ge 2 ] || die "$1 needs a value (./run-lab4.sh $COMMAND --help lists the options)"
    case "$1" in
      -p|--proto) PROTO="$2" ;;
      -a|--addr)
        [ "$COMMAND" = broker ] || die "$1 is an option of the broker; $COMMAND takes -b BROKER"
        ADDR="$2" ;;
      -d|--data)
        [ "$COMMAND" = broker ] || die "$1 is an option of the broker; $COMMAND takes -b BROKER"
        DATA="$2" ;;
      -b|--broker)
        [ "$COMMAND" != broker ] || die "$1 is an option of subscriber and publisher; the broker takes -a HOST:PORT"
        BROKER="$2"; GIVEN_BROKER=1 ;;
    esac
    shift 2
  done
  case "$PROTO" in ''|http|grpc) ;; *) die "the protocol must be http or grpc, not '$PROTO'" ;; esac
  # In a terminal the runner asks for what the options left out. Piped or redirected input gets the defaults.
  if terminal_input; then
    if [ "$COMMAND" = broker ]; then
      if [ -z "$PROTO" ]; then
        ask "Protocol, http or grpc [http]: "
        PROTO="${ANSWER:-http}"
        case "$PROTO" in http|grpc) ;; *) die "the protocol must be http or grpc, not '$PROTO'" ;; esac
      fi
      if [ -z "$ADDR" ]; then
        if [ "$PROTO" = grpc ]; then port_default=5000; else port_default=8080; fi
        ask "Port to run the broker on [$port_default]: "
        port="${ANSWER:-$port_default}"
        valid_port "$port" || die "the port must be a number from 1 to 65535, not '$port'"
        ADDR="0.0.0.0:$port"
      fi
    fi
  fi
  DATA="${DATA:-$HOME/lab4-data}"
  if [ "$COMMAND" = broker ]; then
    PROTO="${PROTO:-http}"
    if [ "$PROTO" = grpc ]; then ADDR_DEFAULT=0.0.0.0:5000; else ADDR_DEFAULT=0.0.0.0:8080; fi
    ADDR="${ADDR:-$ADDR_DEFAULT}"
    case "$ADDR" in
      *:*) port="${ADDR##*:}"; case "$port" in ''|*[!0-9]*) die "the address must be HOST:PORT, for example 0.0.0.0:8080, not '$ADDR'" ;; esac ;;
      *) die "the address must be HOST:PORT, for example 0.0.0.0:8080, not '$ADDR'" ;;
    esac
  else
    # BROKER is what the client gets as arguments: one address, or two (HTTP first, then gRPC) when none is given
    if [ -n "$BROKER" ]; then
      case "$BROKER" in *://*) ;; *) [ -n "$PROTO" ] && BROKER="$PROTO://$BROKER" ;; esac
    elif [ "$PROTO" = grpc ]; then BROKER="grpc://localhost:5000"
    elif [ "$PROTO" = http ]; then BROKER="http://localhost:8080"
    else BROKER="localhost:8080 localhost:5000"
    fi
  fi
}

# is_stale <broker|publisher|subscriber>: true when the program is missing or a source is newer than it.
is_stale() {
  local kind="$1" exe part found
  exe="$BIN/$(program_name "$kind")"
  part="$REPO/Lab4/$(part_dir "$kind")"
  [ -e "$exe" ] || return 0
  if [ "$kind" = broker ]; then
    local dirs=("$part/broker")
    [ "$PROTO" = grpc ] && dirs+=("$REPO/Lab4/part2-grpc/proto")
    found=$(find "${dirs[@]}" \( -name bin -o -name obj \) -prune -o \
      \( -name '*.cs' -o -name '*.csproj' -o -name '*.proto' \) -newer "$exe" -print -quit 2>/dev/null)
  else
    found=$(find "$part/go" -name '*.go' -newer "$exe" -print -quit 2>/dev/null)
  fi
  [ -n "$found" ]
}

# ensure_program <broker|publisher|subscriber>: builds the program into dist/ when it is missing or older
# than its sources.
ensure_program() {
  local kind="$1" part
  is_stale "$kind" || return 0
  part="$REPO/Lab4/$(part_dir "$kind")"
  mkdir -p "$BIN"
  if [ "$kind" = broker ]; then
    command -v dotnet >/dev/null 2>&1 || die "$(program_name broker) is not built, and the .NET SDK is not installed (SDK 10: https://dotnet.microsoft.com/download)."
    say "Building the $PROTO broker (C#). The first build takes a minute..."
    dotnet publish "$part/broker" -c Release -o "$BIN" --nologo -v quiet -p:AssemblyName="lab4-$PROTO-broker" \
      || die "the broker did not build; the messages above say why"
  else
    command -v go >/dev/null 2>&1 || die "$(program_name "$kind") is not built, and Go is not installed (Go 1.26 or later: https://go.dev/dl)."
    say "Building the $kind (Go)..."
    (cd "$part/go" && CGO_ENABLED=0 go build -o "$BIN/$(program_name "$kind")" "./$kind") \
      || die "the $kind did not build; the messages above say why"
  fi
}

# ensure_files <folder>: copies the sample files of the lab into the broker's folder, once.
ensure_files() {
  local dir="$1"
  mkdir -p "$dir"
  if [ ! -e "$dir/tokens.txt" ] && [ -f "$REPO/Lab4/tokens.example.txt" ]; then
    cp "$REPO/Lab4/tokens.example.txt" "$dir/tokens.txt"
  fi
  if [ ! -e "$dir/subscribers.txt" ] && [ -f "$REPO/Lab4/subscribers.example.txt" ]; then
    cp "$REPO/Lab4/subscribers.example.txt" "$dir/subscribers.txt"
  fi
}

# lan_addresses: the addresses other devices can use for a broker that listens on every address.
lan_addresses() {
  local ips
  ips=$( (ip -4 -o addr show 2>/dev/null || ifconfig 2>/dev/null) | grep -oE '([0-9]{1,3}\.){3}[0-9]{1,3}' | grep -v '^127\.' | sort -u)
  [ -n "$ips" ] || return 0
  local port="${ADDR##*:}" ip
  for ip in $ips; do
    if [ "$PROTO" = grpc ]; then say "   other devices: -b $ip:$port"; else say "   other devices: -b http://$ip:$port"; fi
  done
}

# The discovery (as in the Windows runner, and the Lab 3 chat): a broker that listens on the network answers a UDP
# ping on DISCOVERY_PORT with "NP-LAB4 HERE <proto> <port>"; a client that has no broker on its own computer pings
# the network and takes the broker that answers. python3 does the UDP part.
DISCOVERY_PORT=5099

RESPONDER='
import socket, sys
port, reply = int(sys.argv[1]), sys.argv[2].encode()
s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
try:
    s.bind(("", port))
except OSError:
    sys.exit(1)
while True:
    data, addr = s.recvfrom(512)
    if data.strip() == b"NP-LAB4 FIND":
        s.sendto(reply, addr)
'

FINDER='
import re, socket, sys, time
targets, seconds, proto = sys.argv[1].split(","), float(sys.argv[2]), sys.argv[3]
s = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
s.setsockopt(socket.SOL_SOCKET, socket.SO_BROADCAST, 1)
s.settimeout(0.2)
for t in targets:
    try:
        s.sendto(b"NP-LAB4 FIND", (t, 5099))
    except OSError:
        pass
found = []
end = time.time() + seconds
while time.time() < end:
    try:
        data, addr = s.recvfrom(512)
    except OSError:
        continue
    m = re.match(rb"NP-LAB4 HERE (http|grpc) (\d+)$", data.strip())
    if not m or (proto and m.group(1).decode() != proto):
        continue
    url = "%s://%s:%s" % (m.group(1).decode(), addr[0], m.group(2).decode())
    if url not in found:
        found.append(url)
print("\n".join(found))
'

# start_responder: answers the pings while the broker runs (a background python3, stopped when the runner ends).
start_responder() {
  if ! command -v python3 >/dev/null 2>&1; then
    say "   Other computers cannot find this broker by themselves: python3 is not installed. Give the address with -b."
    return 0
  fi
  python3 -c "$RESPONDER" "$DISCOVERY_PORT" "NP-LAB4 HERE $PROTO ${ADDR##*:}" &
  RESPONDER_PID=$!
  sleep 0.4
  if kill -0 "$RESPONDER_PID" 2>/dev/null; then
    say "   Other computers on this network find this broker by themselves; -b is needed only if they do not."
  else
    RESPONDER_PID=""
    say "   Other computers cannot find this broker by themselves: UDP port $DISCOVERY_PORT is used by another program or broker on this computer."
  fi
}

stop_responder() {
  if [ -n "${RESPONDER_PID:-}" ]; then
    kill "$RESPONDER_PID" 2>/dev/null || true
    wait "$RESPONDER_PID" 2>/dev/null || true
    RESPONDER_PID=""
  fi
}

# local_broker <proto>: true when a broker answers on this computer at the port of its protocol.
local_broker() {
  local ports p
  case "$1" in grpc) ports="5000" ;; http) ports="8080" ;; *) ports="8080 5000" ;; esac
  for p in $ports; do
    if (exec 3<>"/dev/tcp/127.0.0.1/$p") 2>/dev/null; then return 0; fi
  done
  return 1
}

# search_network: asks the network for brokers (a UDP ping, as in the Lab 3 chat). Prints one http://IP:PORT or
# grpc://IP:PORT per line, for the protocol given (or both).
search_network() {
  local list targets
  if ! command -v python3 >/dev/null 2>&1; then
    say "python3 is not installed, so the network cannot be searched."
    return 0
  fi
  list=$( (ip -4 -o addr show 2>/dev/null; ifconfig 2>/dev/null) | grep -oE '(brd|broadcast) [0-9.]+' | awk '{print $2}' | sort -u )
  targets=$(printf '%s\n' 255.255.255.255 $list | sort -u | paste -sd, -)
  python3 -c "$FINDER" "$targets" 2 "$PROTO" 2>/dev/null || true
}

# find_network_broker: no broker runs on this computer, so the network is asked. One broker that answers is used;
# several are listed for a choice. When none answers, a terminal asks for the address (Enter searches again);
# without a terminal the defaults are kept, and the runner says so. Sets BROKER when a broker is chosen.
find_network_broker() {
  local found count choice
  while :; do
    say "No broker runs on this computer. Looking for one on the network..."
    found=$(search_network)
    count=$(printf '%s\n' "$found" | grep -c . || true)
    if [ "$count" -gt 0 ]; then break; fi
    say "No broker answers on the network."
    if ! terminal_input; then
      say "Trying localhost:8080 and localhost:5000. To use a broker on another computer, give its address with -b,"
      say "for example -b grpc://192.168.1.41:5000."
      return 0
    fi
    say "Give the broker's address, for example grpc://192.168.1.41:5000 (the broker window shows it as"
    say "'other devices: -b ...'), or press Enter to search again."
    ask "Broker address (Enter to search again): " || return 0
    if [ -n "$ANSWER" ]; then
      BROKER="$ANSWER"
      case "$BROKER" in *://*) ;; *) [ -n "$PROTO" ] && BROKER="$PROTO://$BROKER" ;; esac
      say "Using the broker at $BROKER."
      return 0
    fi
  done
  if [ "$count" -eq 1 ] || ! terminal_input; then
    BROKER=$(printf '%s\n' "$found" | head -n 1)
    say "Found the broker at $BROKER."
    return 0
  fi
  say "More than one broker answers on the network:"
  printf '%s\n' "$found" | while IFS= read -r line; do say "  $line"; done
  ask "Which one? [1]: " || ANSWER=""
  choice="${ANSWER:-1}"
  case "$choice" in ''|*[!0-9]*) choice=1 ;; esac
  if [ "$choice" -lt 1 ] || [ "$choice" -gt "$count" ]; then choice=1; fi
  BROKER=$(printf '%s\n' "$found" | sed -n "${choice}p")
}

run_broker() {
  ensure_program broker
  ensure_files "$DATA"
  say "Broker ($PROTO) on $ADDR, folder $DATA. Ctrl+C stops it."
  RESPONDER_PID=""
  case "$ADDR" in 0.0.0.0:*) lan_addresses; start_responder ;; esac
  set -- -addr "$ADDR" -data "$DATA" -tokens "$DATA/tokens.txt"
  [ -f "$DATA/subscribers.txt" ] && set -- "$@" -subscribers "$DATA/subscribers.txt"
  trap stop_responder EXIT
  trap 'stop_responder; exit 130' INT TERM HUP
  "$BIN/$(program_name broker)" "$@"
  exit $?
}

run_client() {
  ensure_program "$COMMAND"
  if [ -z "${GIVEN_BROKER:-}" ] && ! local_broker "$PROTO"; then find_network_broker; fi
  # $BROKER is one address, or the two default addresses: word splitting passes each one on
  # shellcheck disable=SC2086
  exec "$BIN/$(program_name "$COMMAND")" $BROKER
}

# run_one <command> options...: parses the options, then runs the command. The broker and the client replace this
# shell (exec), so run_menu runs each one in a subshell instead.
run_one() {
  parse_options "$@"
  case "$COMMAND" in
    broker) run_broker ;;
    *) run_client ;;
  esac
}

# run_menu: the step-by-step menu, for a terminal with no command. It asks what to start, runs it, and asks again
# when the program ends, until q. A wrong option or an error goes back to the menu. Ctrl+C stops the program only:
# the menu ignores it, and the program (a child, which gets the normal Ctrl+C back) ends.
run_menu() {
  local choice code answer
  trap 'printf "\n"' INT
  while true; do
    say ""
    say "What do you want to start?"
    say "  1  broker       a Lab 4 broker: asks for its protocol (http or grpc) and its port"
    say "  2  subscriber   a subscriber prompt"
    say "  3  publisher    a publisher prompt"
    say "  h  help         the commands and their options"
    say "  q  quit"
    ask "Choose 1, 2, 3, h or q: " || { trap - INT; say ""; return 0; }
    answer="$(printf '%s' "$ANSWER" | tr -d ' \t\r' | tr '[:upper:]' '[:lower:]')"
    case "$answer" in
      1|broker) choice=broker ;;
      2|subscriber) choice=subscriber ;;
      3|publisher) choice=publisher ;;
      h|help) usage; continue ;;
      q|quit|exit) trap - INT; return 0 ;;
      *) say "'$ANSWER' is not a choice: type 1, 2, 3, h or q"; continue ;;
    esac
    ( run_one "$choice" ); code=$?
    say ""
    say "$choice ended (exit code $code)."
  done
}

main() {
  if [ $# -eq 0 ]; then
    # no command: in a terminal, the step-by-step menu; with redirected input, the usage
    detect_platform
    if terminal_input; then run_menu; exit 0; fi
    usage; exit 0
  fi
  case "$1" in
    -h|--help|help) usage; exit 0 ;;
    broker|subscriber|publisher) ;;
    *) usage >&2; die "unknown command '$1': use broker, subscriber or publisher" ;;
  esac
  detect_platform
  run_one "$@"
}

main "$@"
