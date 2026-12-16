#!/usr/bin/env bash
# Connect this computer to a Lab 4 broker that runs on another computer, over SSH.
#
#   ./connect.sh
#
# It asks for the broker computer's address, your SSH user name there, the SSH port and the broker to reach
# (http, grpc or both). Then it opens an SSH session that forwards the broker's port to this computer (ssh -L).
# While the session is open, run-lab4.sh subscriber and publisher find the broker at localhost, as if it ran here.
# The broker computer needs an SSH server running; see RUN-LAB4.md.

set -u

say() { printf '%s\n' "$*"; }
die() { printf 'ERROR %s\n' "$*" >&2; exit 1; }

# ask <question>: prints the question and reads one line into ANSWER (empty for Enter).
ask() {
  printf '%s' "$1"
  ANSWER=""
  IFS= read -r ANSWER || die "no answer; nothing was connected"
}

# valid_port <text>: true for a number from 1 to 65535.
valid_port() {
  case "$1" in ''|*[!0-9]*) return 1 ;; esac
  [ "$1" -ge 1 ] && [ "$1" -le 65535 ]
}

# port_busy <port>: true when something on this computer already listens on the port.
port_busy() {
  (: < "/dev/tcp/127.0.0.1/$1") 2>/dev/null
}

# ssh_hint: how to install the ssh client on this system.
ssh_hint() {
  case "$(uname -s)" in
    Darwin) say "On macOS ssh comes with the system. If it is missing, run: xcode-select --install" ;;
    MINGW*|MSYS*|CYGWIN*) say "Git for Windows includes ssh: https://git-scm.com/download/win" ;;
    *) say "Debian or Ubuntu:  sudo apt install openssh-client"
       say "Fedora or RHEL:    sudo dnf install openssh-clients"
       say "Arch Linux:        sudo pacman -S openssh" ;;
  esac
}

main() {
  if ! command -v ssh >/dev/null 2>&1; then
    say "The ssh client is not installed on this computer. Install it, then run this again:"
    ssh_hint
    exit 1
  fi

  ask "Broker computer, host name or IP address (for example 192.168.1.20): "
  HOST="$ANSWER"
  case "$HOST" in ""|-*|*[[:space:]]*) die "type the host name or IP address of the broker computer, without spaces" ;; esac

  ask "SSH user name on the broker computer (Enter for the name used on this computer): "
  SSH_USER="$ANSWER"
  case "$SSH_USER" in *[[:space:]]*) die "the user name must not contain spaces" ;; esac
  TARGET="$HOST"
  [ -n "$SSH_USER" ] && TARGET="$SSH_USER@$HOST"

  ask "SSH port on the broker computer [22]: "
  SSH_PORT="${ANSWER:-22}"
  valid_port "$SSH_PORT" || die "the SSH port must be a number from 1 to 65535, not '$SSH_PORT'"

  ask "Broker to reach: 1 http (port 8080), 2 grpc (port 5000), 3 both [3]: "
  case "$(printf '%s' "$ANSWER" | tr -d ' \t\r' | tr '[:upper:]' '[:lower:]')" in
    ""|3|both) PORTS="8080 5000" ;;
    1|http) PORTS="8080" ;;
    2|grpc) PORTS="5000" ;;
    *) die "answer 1, 2 or 3, not '$ANSWER'" ;;
  esac

  # A port that this computer already uses (for example a broker started here) would stop the forwarding.
  busy=""
  for p in $PORTS; do
    port_busy "$p" && busy="$busy $p"
  done
  if [ -n "$busy" ]; then
    say "WARNING: something on this computer already uses port$busy, for example a broker started here."
    say "The connection needs the port free. Stop that program, or choose the other broker, then run this again."
    exit 1
  fi

  # The session forwards each port: localhost:PORT here goes to port PORT on the broker computer.
  set -- -o ServerAliveInterval=30 -o ServerAliveCountMax=3 -o ExitOnForwardFailure=yes -p "$SSH_PORT"
  for p in $PORTS; do set -- "$@" -L "$p:localhost:$p"; done

  say ""
  say "Connecting to $TARGET (SSH port $SSH_PORT). This computer's localhost forwards to the broker computer:"
  for p in $PORTS; do say "  localhost:$p  is port $p on the broker computer"; done
  say ""
  say "Leave this window open. The first time, SSH asks you to confirm the broker computer's key: type yes."
  say "Then, in other windows on this computer:"
  say "  1. On the broker computer, start the broker: ./run-lab4.sh broker (or run-lab4.cmd broker)."
  say "  2. Here: ./run-lab4.sh subscriber (or publisher). If it says no broker answers, type /port 8080"
  say "     (or /port 5000 for grpc) at its prompt."
  say "  3. Type exit in this window to close the connection."
  say ""
  exec ssh "$@" "$TARGET"
}

main "$@"
