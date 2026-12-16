#!/usr/bin/env bash
# connect.sh: run this on the other computer (Linux, macOS, or Git Bash on Windows). It connects to the Lab 4 broker
# on the broker computer over SSH, and forwards the broker's ports to this computer. The connection line comes from
# connect.cmd, which runs on the broker computer.
#
#   ./connect.sh                            asks you to paste the connection line
#   ./connect.sh ann@192.168.1.20:22        uses the line given here
#   ./connect.sh lab4-connect-info.txt      uses the line saved in a file (copy that file from the broker computer)
#
# After that it asks only for the Windows password of that account. The connection stays open until you type exit.
# In another window, run-lab4.sh subscriber or publisher finds the broker at localhost.

set -u

say() { printf '%s\n' "$*"; }
die() { printf 'ERROR %s\n' "$*" >&2; exit 1; }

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

# trim <text>: prints the text without carriage returns and without spaces at either end.
trim() {
  local t="${1//$'\r'/}"
  t="${t#"${t%%[![:space:]]*}"}"
  t="${t%"${t##*[![:space:]]}"}"
  printf '%s' "$t"
}

# line_from_file <file>: prints the first line that is neither empty nor a comment (#).
line_from_file() {
  local raw line
  while IFS= read -r raw || [ -n "$raw" ]; do
    line="$(trim "$raw")"
    case "$line" in ''|'#'*) continue ;; esac
    printf '%s' "$line"
    return 0
  done < "$1"
  return 1
}

main() {
  if ! command -v ssh >/dev/null 2>&1; then
    say "The ssh client is not installed on this computer. Install it, then run this again:"
    ssh_hint
    exit 1
  fi

  local input
  if [ $# -eq 0 ]; then
    printf '%s' "Paste the connection line from the broker computer: "
    IFS= read -r input || die "no connection line was given"
  elif [ -f "$1" ]; then
    input="$(line_from_file "$1")" || die "no connection line in '$1'"
  else
    input="$*"
  fi
  local line
  line="$(trim "$input")"
  [ -n "$line" ] || die "no connection line was given"

  # The line is name@address:port. The name may contain spaces; the last @ and the last : separate the parts.
  case "$line" in
    *@*:*) ;;
    *) die "the connection line looks like ann@192.168.1.20:22, not '$line'" ;;
  esac
  SSH_USER="${line%@*}"
  local rest="${line##*@}"
  SSH_HOST="${rest%:*}"
  SSH_PORT="${rest##*:}"
  case "$SSH_USER" in ""|-*) die "the name before the @ is missing or not valid" ;; esac
  case "$SSH_HOST" in ""|-*|*:*|*[[:space:]]*) die "the address in the connection line is not valid: '$SSH_HOST'" ;; esac
  valid_port "$SSH_PORT" || die "the port in the connection line must be a number from 1 to 65535"

  # A port that this computer already uses (for example a broker started here) would stop the forwarding.
  local busy="" p
  for p in 8080 5000; do
    port_busy "$p" && busy="$busy $p"
  done
  if [ -n "$busy" ]; then
    say "WARNING: something on this computer already uses port$busy, for example a broker started here."
    say "The connection needs these ports for the broker on the other computer. Stop that program, then run this again."
    exit 1
  fi

  say ""
  say "Connecting to $SSH_USER@$SSH_HOST (SSH port $SSH_PORT). The broker's ports are forwarded to this computer."
  say "Type the Windows password of $SSH_USER when asked. Then leave this window open."
  say "The broker must run on the broker computer (connect.cmd there says whether it does)."
  say "In another window here, from the repository folder: ./run-lab4.sh subscriber   (or publisher)"
  say "The first time, this computer saves the broker's key without asking. Type exit here to disconnect."
  say ""
  exec ssh -o ServerAliveInterval=30 -o ServerAliveCountMax=3 -o ExitOnForwardFailure=yes \
    -o StrictHostKeyChecking=accept-new -p "$SSH_PORT" \
    -L 8080:localhost:8080 -L 5000:localhost:5000 "$SSH_USER@$SSH_HOST"
}

main "$@"
