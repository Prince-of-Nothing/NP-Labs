#!/usr/bin/env python3
"""Smoke test of the startup scripts (run-lab4.sh and run-lab4.ps1), not of the brokers.

It runs the real script with its output captured through pipes, as a build job or another
script would, and checks: up (background broker, ready when it returns), a second up, status,
the port check of broker and demo, publish with the default token, down, stop, and bad input.

Usage: python tests/runner_smoke.py [sh|ps1|all]     (default: ps1 on Windows, sh elsewhere)
Needs the Go toolchain once (the script builds the programs) and free ports 18100-18199.
Every run uses a fresh work folder in the system temp folder; nothing in the repository changes.
"""
import os
import platform
import shutil
import socket
import subprocess
import sys
import tempfile

WIN = os.name == "nt"
REPO = os.path.dirname(os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
RESULTS = []


def free_port():
    with socket.socket() as s:
        s.bind(("127.0.0.1", 0))
        return s.getsockname()[1]


def check(name, ok, detail=""):
    RESULTS.append(ok)
    print(f"  [{'PASS' if ok else 'FAIL'}] {name}" + ("" if ok else f"  -- {detail.strip()[:300]}"))


def find_bash():
    """The bash that runs run-lab4.sh. On Windows, "bash" on the PATH is often the WSL stub in
    System32, which does not work without a distribution, so Git Bash is looked up first."""
    if WIN:
        git = shutil.which("git")
        candidates = []
        if git:
            root = os.path.dirname(os.path.dirname(git))  # ...\Git\cmd\git.exe -> ...\Git
            candidates += [os.path.join(root, "bin", "bash.exe"), os.path.join(root, "usr", "bin", "bash.exe")]
        candidates += [r"C:\Program Files\Git\bin\bash.exe", r"C:\Program Files (x86)\Git\bin\bash.exe"]
        for c in candidates:
            if os.path.isfile(c):
                return c
        return None
    return shutil.which("bash")


def runner_cmd(kind):
    if kind == "ps1":
        return ["powershell.exe", "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", os.path.join(REPO, "run-lab4.ps1")]
    return [find_bash(), os.path.join(REPO, "run-lab4.sh")]


def run(kind, env, *args, stdin_text="", timeout=120):
    """Runs the script with stdout and stderr in one pipe. A hang is a failure, not a stall."""
    try:
        p = subprocess.run(runner_cmd(kind) + list(args), env=env, input=stdin_text, capture_output=True,
                           text=True, timeout=timeout)
        out = (p.stdout or "") + (p.stderr or "")
        return p.returncode, out
    except subprocess.TimeoutExpired as e:
        return 124, f"TIMEOUT after {timeout}s (the script did not return) {e.stdout or ''}"


def lab_running():
    if WIN:
        out = subprocess.run(["tasklist", "/FO", "CSV", "/NH", "/FI", "IMAGENAME eq lab4-*"], capture_output=True, text=True).stdout
        return "lab4-" in out
    out = subprocess.run(["ps", "-eo", "args="], capture_output=True, text=True).stdout
    return any("lab4-" in line and "runner_smoke" not in line for line in out.splitlines())


def port_open(port):
    with socket.socket() as s:
        s.settimeout(1)
        return s.connect_ex(("127.0.0.1", port)) == 0


def suite(kind):
    print(f"== {kind}")
    if lab_running():
        print("  Lab 4 programs are already running; stop them first (run-lab4 stop).")
        check("no Lab 4 program running before the test", False, "stop them first")
        return
    work = tempfile.mkdtemp(prefix=f"lab4-runner-{kind}-")
    http, grpc, demo_http = free_port(), free_port(), free_port()
    env = dict(os.environ, LAB4_WORK=work, LAB4_HTTP_PORT=str(http), LAB4_GRPC_PORT=str(grpc),
               LAB4_DEMO_HTTP_PORT=str(demo_http))
    try:
        rc, out = run(kind, env, "up", "http")
        check("up http returns, through a pipe", rc == 0 and "running in the background" in out, out)
        check("the broker answers when up returns", port_open(http))
        check("up prints the address for this computer", f"http://127.0.0.1:{http}" in out, out)

        rc, out = run(kind, env, "up", "http")
        check("a second up does not start another broker", rc == 0 and "already runs" in out, out)

        rc, out = run(kind, env, "status")
        check("status lists the broker and its port", "lab4-http-broker" in out and str(http) in out, out)

        rc, out = run(kind, env, "broker", "http")
        check("broker on a taken port is refused with a message", rc != 0 and "already in use" in out, out)

        rc, out = run(kind, env, "publish", "http", f"http://127.0.0.1:{http}", "grades", stdin_text="hello\n")
        check("publish with the default token is accepted (202)", "202" in out, out)

        rc, out = run(kind, env, "publish", "http", f"http://127.0.0.1:{http}",
                      stdin_text="/login phone tok-phone\n/publish grades \"from the shell\"\n/publish news nope\n")
        check("publish with only the address opens the shell", "/login" in out and "Published grades #2 as phone" in out, out)
        check("the shell explains a refused topic", "may not publish to news" in out, out)

        rc, out = run(kind, env, "up", "grpc", f"127.0.0.1:{grpc}")
        check("up grpc on the loopback address", rc == 0 and port_open(grpc), out)
        rc, out = run(kind, env, "publish", "grpc", f"127.0.0.1:{grpc}", "grades", stdin_text="hello\n")
        check("grpc publish with the default token", "Published id=1" in out, out)
        rc, out = run(kind, env, "publish", "grpc", f"127.0.0.1:{grpc}", stdin_text="/login phone tok-phone\n/publish grades shell message\n")
        check("grpc publish with only the address opens the shell", "Published grades #2 as phone" in out, out)

        rc, out = run(kind, env, "down", "http")
        check("down http stops the http broker only", "Stopped the http broker" in out, out)
        check("the http port is free again", not port_open(http))
        check("the grpc broker still runs", port_open(grpc))

        rc, out = run(kind, env, "stop")
        check("stop ends every Lab 4 program", "Stopped" in out and not lab_running(), out)
        rc, out = run(kind, env, "stop")
        check("stop with nothing running says so", "No Lab 4 processes" in out, out)
        rc, out = run(kind, env, "down")
        check("down with nothing running says so", "No background broker" in out, out)

        rc, out = run(kind, env, "up", "http", f"0.0.0.0:{demo_http}")
        check("a broker on the demo port starts", rc == 0, out)
        rc, out = run(kind, env, "demo", "http")
        check("the demo refuses a taken port", rc != 0 and "already in use" in out, out)
        run(kind, env, "stop")

        rc, out = run(kind, env, "up", "nope")
        check("up with a wrong protocol exits with an error", rc != 0 and "usage" in out, out)
        rc, out = run(kind, env, "up", "http", "nonsense")
        check("up with a wrong address exits with an error", rc != 0 and "host:port" in out, out)
        rc, out = run(kind, env, "help")
        check("help prints the usage and returns", rc == 0 and "up" in out and "down" in out, out)
    finally:
        run(kind, env, "stop")
        shutil.rmtree(work, ignore_errors=True)
    check("nothing is left running", not lab_running())


def main():
    arg = sys.argv[1] if len(sys.argv) > 1 else ("ps1" if WIN else "sh")
    kinds = ["sh", "ps1"] if arg == "all" else [arg]
    if arg == "all" and not WIN:
        kinds = ["sh"]
    for kind in kinds:
        if kind == "sh" and not find_bash():
            print("== sh: bash not found, skipped")
            continue
        suite(kind)
    failed = RESULTS.count(False)
    print(f"\nSUMMARY: {len(RESULTS) - failed} passed, {failed} failed, {len(RESULTS)} checks")
    return 1 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
