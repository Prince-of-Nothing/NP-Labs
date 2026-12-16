#!/usr/bin/env bash
# Lab 4 runner for Linux, macOS and Git Bash: three commands, one for each program of the lab.
#
#   ./run-lab4.sh broker        the broker, in this window until Ctrl+C
#   ./run-lab4.sh subscriber    a prompt: /register or /login, then /subscribe "topic"
#   ./run-lab4.sh publisher     a prompt: /register or /login, then /create_topic, /publish, ...
#   ./run-lab4.sh               no command: in a terminal it asks step by step what to start, and again after
#                               each program ends (q quits). The same menu as run-lab4.ps1.
#
# In a terminal the runner asks step by step: the broker asks its protocol and port (unless -p and -a are given),
# and a client asks the protocol and the port of its broker (unless -b is given). Piped input gets no questions.
# When no broker answers, the client's prompt still starts, and /port N at the prompt sets the port of the broker.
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
                          localhost for http and every address (0.0.0.0) for grpc, so other devices can
                          connect. 0.0.0.0:8080 lets other devices connect to http too.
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
                          uses the first one that answers. If none answers, the prompt still starts: set the
                          port with /port N before logging in. Give -b HOST:PORT for a broker on another computer.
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
                          uses the first one that answers. If none answers, the prompt still starts: set the
                          port with /port N before logging in. Give -b HOST:PORT for a broker on another computer.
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

# ask <question>: prints the question on the terminal and reads one line into ANSWER (empty for Enter). At the end of
# the input (Ctrl-D, or a pipe that has run out) it sets ASK_EOF, so the menu can stop instead of asking forever.
ask() {
  printf '%s' "$1" >&2
  ANSWER=""
  ASK_EOF=0
  if ! IFS= read -r ANSWER && [ -z "$ANSWER" ]; then ASK_EOF=1; fi
}

# has_terminal: true when a person types into this shell. Git Bash in its usual window (mintty) gives the shell a pipe
# for stdin, not a terminal, so on MSYS and Cygwin the controlling terminal /dev/tty is checked as well.
has_terminal() {
  [ -t 0 ] && return 0
  case "$(uname -s)" in
    MINGW*|MSYS*|CYGWIN*) (exec </dev/tty) 2>/dev/null ;;
    *) return 1 ;;
  esac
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
  PROTO=""; ADDR=""; DATA=""; BROKER=""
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
        BROKER="$2" ;;
    esac
    shift 2
  done
  case "$PROTO" in ''|http|grpc) ;; *) die "the protocol must be http or grpc, not '$PROTO'" ;; esac
  # In a terminal the runner asks for what the options left out. Piped or redirected input gets the defaults.
  if has_terminal; then
    if [ "$COMMAND" != broker ] && [ -z "$BROKER" ]; then
      if [ -z "$PROTO" ]; then
        ask "Protocol of the broker: auto, http or grpc [auto]: "
        answer="${ANSWER:-auto}"
        case "$answer" in
          auto) ;;
          http|grpc) PROTO="$answer" ;;
          *) die "the protocol must be auto, http or grpc, not '$answer'" ;;
        esac
      fi
      ask "Port of the broker, or Enter to look at 8080 and then 5000: "
      if [ -n "$ANSWER" ]; then
        valid_port "$ANSWER" || die "the port must be a number from 1 to 65535, not '$ANSWER'"
        BROKER="localhost:$ANSWER"
      fi
    fi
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
        if [ "$PROTO" = grpc ]; then ADDR="0.0.0.0:$port"; else ADDR="localhost:$port"; fi
      fi
    fi
  fi
  DATA="${DATA:-$HOME/lab4-data}"
  if [ "$COMMAND" = broker ]; then
    PROTO="${PROTO:-http}"
    if [ "$PROTO" = grpc ]; then ADDR_DEFAULT=0.0.0.0:5000; else ADDR_DEFAULT=localhost:8080; fi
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

run_broker() {
  ensure_program broker
  ensure_files "$DATA"
  say "Broker ($PROTO) on $ADDR, folder $DATA. Ctrl+C stops it."
  case "$ADDR" in 0.0.0.0:*) lan_addresses ;; esac
  set -- -addr "$ADDR" -data "$DATA" -tokens "$DATA/tokens.txt"
  [ -f "$DATA/subscribers.txt" ] && set -- "$@" -subscribers "$DATA/subscribers.txt"
  exec "$BIN/$(program_name broker)" "$@"
}

run_client() {
  ensure_program "$COMMAND"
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
    ask "Choose 1, 2, 3, h or q: "
    if [ "$ASK_EOF" = 1 ]; then say ""; trap - INT; return 0; fi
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
    if has_terminal; then run_menu; exit 0; fi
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
