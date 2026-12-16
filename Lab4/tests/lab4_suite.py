#!/usr/bin/env python3
"""Lab 4 checks beyond the guided demo: admin CLI, input robustness (HTTP),
two publishers into one topic (HTTP and gRPC), and subscriber accounts: the C# brokers
(HTTP and gRPC) with the Go publishers and subscribers.

Usage: python tests/lab4_suite.py [phase ...]    phases: admin robust multi slow accounts create hashing wildcard shell busyport
       (default: all of them; about 4 minutes on Windows, the 408 and stall checks wait 30 s each)
Needs: the six programs in LAB4_BIN (default: dist/<system>-<processor> of the repository, which
run-lab4.sh and run-lab4.cmd build): the C# brokers and the Go publishers and subscribers.
Environment: LAB4_BIN (the programs), LAB4_ROOT (the Lab4 folder), LAB4_RUNS (scratch folder).
Every run uses a fresh folder under LAB4_RUNS (default: the system temp folder); nothing in the
repository is changed.
"""
import http.client
import json
import os
import re
import signal
import socket
import subprocess
import sys
import threading
import time
import urllib.error
import urllib.request

# Windows has no SIGKILL, SIGSTOP or SIGCONT, and a signal can only be sent to a process
# that has its own process group. The shim below keeps every check the same on Windows:
# SIGINT becomes Ctrl+Break, SIGTERM and SIGKILL become a kill, and pausing uses NtSuspendProcess.
WIN = os.name == "nt"
NEWGROUP = subprocess.CREATE_NEW_PROCESS_GROUP if WIN else 0
SIGKILL_SIG = getattr(signal, "SIGKILL", signal.SIGTERM)


def suspend(pid, resume=False):
    """Pauses (SIGSTOP) or resumes (SIGCONT) a process."""
    if not WIN:
        os.kill(pid, signal.SIGCONT if resume else signal.SIGSTOP)
        return
    import ctypes
    from ctypes import wintypes
    k32 = ctypes.WinDLL("kernel32", use_last_error=True)
    k32.OpenProcess.restype = wintypes.HANDLE
    k32.OpenProcess.argtypes = [wintypes.DWORD, wintypes.BOOL, wintypes.DWORD]
    h = k32.OpenProcess(0x0800, False, pid)  # PROCESS_SUSPEND_RESUME
    if not h:
        raise OSError(ctypes.get_last_error(), "OpenProcess failed")
    try:
        ntdll = ctypes.WinDLL("ntdll")
        fn = ntdll.NtResumeProcess if resume else ntdll.NtSuspendProcess
        fn.argtypes = [wintypes.HANDLE]
        status = fn(h)
        if status != 0:
            raise OSError(f"NtSuspendProcess/NtResumeProcess status {status:#x}")
    finally:
        k32.CloseHandle(h)

import platform
import tempfile

# Defaults are relative to this file: tests/ lives in the Lab4 folder, the repository is one level up.
ROOT = os.environ.get("LAB4_ROOT", os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
_REPO = os.path.dirname(ROOT)
_ARCH = {"x86_64": "amd64", "amd64": "amd64", "aarch64": "arm64", "arm64": "arm64"}.get(platform.machine().lower(), platform.machine().lower())
_OS = {"windows": "windows", "linux": "linux", "darwin": "darwin"}.get(platform.system().lower(), platform.system().lower())
BIN = os.environ.get("LAB4_BIN", os.path.join(_REPO, "dist", f"{_OS}-{_ARCH}"))
RUNS = os.environ.get("LAB4_RUNS", os.path.join(tempfile.gettempdir(), "lab4-tests", "runs"))

BROKERS = ("cs",)   # the broker is C#; the clients are Go (the name "cs" stays in the group names)

RESULTS = []   # (group, name, ok, detail)
PROCS = []     # every started process, stopped at the end


def check(group, name, ok, detail=""):
    RESULTS.append((group, name, bool(ok), detail))
    mark = "PASS" if ok else "FAIL"
    print(f"  [{mark}] {name}" + (f"  -- {detail}" if (detail and not ok) else ""), flush=True)


def free_port():
    s = socket.socket()
    s.bind(("127.0.0.1", 0))
    port = s.getsockname()[1]
    s.close()
    return port


def port_open(port):
    try:
        with socket.create_connection(("127.0.0.1", port), timeout=0.5):
            return True
    except OSError:
        return False


def fresh_dir(*parts):
    import shutil
    d = os.path.join(RUNS, *parts)
    shutil.rmtree(d, ignore_errors=True)  # only ever inside the runs folder
    os.makedirs(d, exist_ok=True)
    return d


def broker_args(kind, proto, port):
    return [f"{BIN}/lab4-{proto}-broker", "-addr", f"127.0.0.1:{port}"]


def admin_args(kind, proto, *args):
    return [f"{BIN}/lab4-{proto}-broker", "admin", *args]


def admin(kind, proto, wd, *args):
    r = subprocess.run(admin_args(kind, proto, *args), cwd=wd, capture_output=True, text=True, timeout=120)
    return r.returncode, (r.stdout + r.stderr)


def start_broker(kind, proto, wd, port, log_name="broker.log"):
    log = open(os.path.join(wd, log_name), "ab")
    p = subprocess.Popen(broker_args(kind, proto, port), cwd=wd, stdout=log, stderr=subprocess.STDOUT, creationflags=NEWGROUP)
    PROCS.append(p)
    deadline = time.time() + 40
    while time.time() < deadline:
        if p.poll() is not None:
            return p
        if port_open(port):
            time.sleep(0.3)
            return p
        time.sleep(0.2)
    raise RuntimeError(f"{kind} {proto} broker did not listen on {port}")


def stop(p, sig=signal.SIGINT, timeout=15):
    if p.poll() is None:
        if not WIN:
            p.send_signal(sig)
        elif sig == signal.SIGINT:
            p.send_signal(signal.CTRL_BREAK_EVENT)
        else:
            p.kill()
    try:
        return p.wait(timeout)
    except subprocess.TimeoutExpired:
        p.kill()
        p.wait()
        return None


def client_bin(lang, role, proto):
    name = {"pub": "publisher", "sub": "subscriber"}[role]
    return [f"{BIN}/lab4-{proto}-{name}"]


def client_url(lang, proto, port):
    return f"http://127.0.0.1:{port}" if proto == "http" else f"127.0.0.1:{port}"


def next_msg(resp):
    """Next message of an NDJSON stream; blank lines are heartbeats and are skipped."""
    while True:
        line = resp.readline()
        if not line:
            raise EOFError("stream closed")
        if line.strip():
            return json.loads(line)


def http_req(port, method, path, body=None, headers=None, timeout=10):
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=timeout)
    try:
        conn.request(method, path, body=body, headers=headers or {})
        r = conn.getresponse()
        return r.status, {k.lower(): v for k, v in r.getheaders()}, r.read()
    finally:
        conn.close()


def stream_head(port, tok, topic="grades"):
    """Status and headers of a subscribe request; the stream itself is not read."""
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=10)
    try:
        conn.request("GET", f"/topics/{topic}/stream", headers={"Authorization": f"Bearer {tok}"})
        r = conn.getresponse()
        return r.status, {k.lower(): v for k, v in r.getheaders()}
    finally:
        conn.close()


def auth(tok):
    return {"Authorization": f"Bearer {tok}", "Content-Type": "application/json"}


def publish_http(port, topic, tok, body):
    return http_req(port, "POST", f"/topics/{topic}/messages", body=json.dumps({"body": body}).encode(), headers=auth(tok))


def read_lines(path, prefix=None):
    if not os.path.exists(path):
        return []
    with open(path, encoding="utf-8", errors="replace") as f:
        lines = [ln.rstrip("\r\n") for ln in f]
    return [ln for ln in lines if prefix is None or ln.startswith(prefix)]


def wait_lines(path, n, prefix, timeout=15):
    deadline = time.time() + timeout
    while time.time() < deadline:
        if len(read_lines(path, prefix)) >= n:
            break
        time.sleep(0.2)
    return read_lines(path, prefix)


def start_client(lang, role, proto, args, out_path):
    f = open(out_path, "ab")
    p = subprocess.Popen(client_bin(lang, role, proto) + args, stdout=f, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL, creationflags=NEWGROUP)
    PROCS.append(p)
    return p


def publish_cli(lang, proto, url, topic, sender, tok, lines):
    r = subprocess.run(client_bin(lang, "pub", proto) + [url, topic, sender, tok], input="\n".join(lines) + "\n",
                       capture_output=True, text=True, timeout=120)
    return r.returncode, r.stdout + r.stderr


def journal_ids(wd, topic):
    path = os.path.join(wd, "broker-data", topic, "messages.journal")
    ids = []
    if not os.path.exists(path):
        return None
    with open(path, encoding="utf-8") as f:
        for ln in f:
            ln = ln.strip()
            if ln:
                try:
                    rec = json.loads(ln)
                    ids.append(rec.get("id", rec.get("Id")))  # Go writes "id", C# writes "Id"
                except (ValueError, AttributeError):
                    ids.append(None)
    return ids


# ---------------------------------------------------------------- admin CLI

def phase_admin():
    print("== admin CLI (no broker running)", flush=True)
    for kind in BROKERS:
        wd = fresh_dir("admin", kind)
        g = f"admin-{kind}"
        rc, out = admin(kind, "http", wd, "publishers", "add", "ana", "grades", "tok-ana-000001")
        check(g, "publishers add ana (given token) exits 0", rc == 0, out)
        rc, out = admin(kind, "http", wd, "publishers", "add", "ana", "news")
        check(g, "duplicate publisher is refused with exit 1", rc == 1, f"rc={rc} {out.strip()}")
        rc, out = admin(kind, "http", wd, "publishers", "add", "bob", "news")
        check(g, "publishers add bob (random token) exits 0 and prints a tok- token", rc == 0 and re.search(r"tok-[0-9a-f]{32}", out), out)
        rc, out = admin(kind, "http", wd, "publishers", "grant", "ana", "news")
        check(g, "grant ana news", rc == 0, out)
        rc, out = admin(kind, "http", wd, "publishers", "revoke", "ana", "grades")
        check(g, "revoke ana grades (last topic left is news)", rc == 0, out)
        rc, out = admin(kind, "http", wd, "publishers", "revoke", "ana", "news")
        check(g, "revoking the last topic is refused (exit 1)", rc == 1, f"rc={rc} {out.strip()}")
        rc, out = admin(kind, "http", wd, "publishers", "rotate", "bob")
        check(g, "rotate bob prints a new token", rc == 0 and re.search(r"tok-[0-9a-f]{32}", out), out)
        rc, out = admin(kind, "http", wd, "publishers", "remove", "bob")
        check(g, "remove bob exits 0", rc == 0, out)
        rc, out = admin(kind, "http", wd, "publishers", "remove", "bob")
        check(g, "remove bob again is refused (exit 1)", rc == 1, f"rc={rc} {out.strip()}")
        rc, out = admin(kind, "http", wd, "publishers", "add", "bad name", "grades")
        check(g, "a name with a space is refused (exit 1)", rc == 1, f"rc={rc} {out.strip()}")
        rc, out = admin(kind, "http", wd, "publishers", "add", "short", "grades", "tok1")
        check(g, "a 4-character token is refused (exit 1)", rc == 1, f"rc={rc} {out.strip()}")
        rc, out = admin(kind, "http", wd, "subscribers", "add", "alice", "grades", "tok-alice-000001")
        check(g, "subscribers add alice (given token) exits 0", rc == 0, out)
        rc, out = admin(kind, "http", wd, "subscribers", "add", "carol", "*", "sub-carol-000001")
        check(g, "subscribers add carol with * exits 0", rc == 0, out)
        rc, out = admin(kind, "http", wd, "subscribers", "rewind", "alice", "grades", "7")
        check(g, "rewind beyond the newest stored id (empty topic) is refused (exit 1)", rc == 1, f"rc={rc} {out.strip()}")
        rc, out = admin(kind, "http", wd, "subscribers", "rewind", "alice", "grades", "0")
        check(g, "subscribers rewind alice grades 0 exits 0", rc == 0, out)
        rc, out = admin(kind, "http", wd, "subscribers", "reset", "alice", "grades")
        check(g, "subscribers reset alice grades exits 0", rc == 0, out)
        rc, out = admin(kind, "http", wd, "topics")
        check(g, "topics exits 0 and has an OWNER column", rc == 0 and "OWNER" in out, out)
        # the comment line and the CRLF endings of an existing file must survive an edit
        tk = os.path.join(wd, "tokens.txt")
        with open(tk, "rb") as f:
            before = f.read()
        with open(tk, "wb") as f:
            f.write(b"# keep this comment\r\n" + before)
        rc, out = admin(kind, "http", wd, "publishers", "add", "dan", "news", "tok-dan-0000001")
        with open(tk, "rb") as f:
            raw = f.read()
        check(g, "comment and CRLF endings survive an add", rc == 0 and raw.startswith(b"# keep this comment\r\n")
              and b"tok-ana-000001 ana grades\r\n" not in raw and raw.count(b"\r\n") == raw.count(b"\n"),
              repr(raw[:200]))
        rc, out = admin(kind, "http", wd, "publishers", "list")
        rc2, out2 = admin(kind, "http", wd, "subscribers", "list")
    # the secrets are hashed: no plain-text token in the file, and the listing says so
    with open(os.path.join(wd, "tokens.txt"), "rb") as f:
        stored = f.read()
    check(g, "tokens file holds hashes, not the tokens", b"tok-ana-000001" not in stored and b"tok-dan-0000001" not in stored
          and re.search(rb"pbkdf2-sha256\$600000\$[A-Za-z0-9+/=]+\$[A-Za-z0-9+/=]+", stored) is not None, repr(stored[:160]))
    rc, out = admin(kind, "http", wd, "publishers", "list")
    check(g, "publishers list shows hashed, never the token", rc == 0 and "hashed" in out and "tok-ana" not in out, out)


# ---------------------------------------------------------------- robustness (HTTP)

def raw_send(port, data, wait_for_reply=False, reply_timeout=5):
    s = socket.create_connection(("127.0.0.1", port), timeout=reply_timeout)
    try:
        s.sendall(data)
        if not wait_for_reply:
            return b""
        chunks = []
        while True:
            try:
                c = s.recv(4096)
            except socket.timeout:
                break
            if not c:
                break
            chunks.append(c)
        return b"".join(chunks)
    finally:
        s.close()


def phase_robust(kind):
    print(f"== HTTP robustness, {kind} broker", flush=True)
    wd = fresh_dir("robust", kind)
    g = f"robust-{kind}"
    admin(kind, "http", wd, "publishers", "add", "root", "grades,news", "tok-root-000001")
    admin(kind, "http", wd, "publishers", "add", "teacher", "grades", "tok-teacher-0001")
    port = free_port()
    b = start_broker(kind, "http", wd, port)
    try:
        T = "tok-root-000001"
        st, h, body = http_req(port, "POST", "/topics/grades/messages", body=b"", headers=auth(T))
        check(g, "empty body -> 400", st == 400, f"status {st}")
        st, h, body = publish_http(port, "grades", T, "   ")
        check(g, "blank body text -> 400", st == 400, f"status {st}")
        st, h, body = http_req(port, "POST", "/topics/grades/messages", body=b"{not json", headers=auth(T))
        check(g, "invalid JSON -> 400", st == 400, f"status {st}")
        st, h, body = http_req(port, "POST", "/topics/grades/messages", body=b"", headers={"Content-Type": "application/json"})
        check(g, "no token on a publish -> 401 with WWW-Authenticate", st == 401 and "bearer" in h.get("www-authenticate", "").lower(),
              f"status {st} headers {h.get('www-authenticate')}")
        st, h, body = http_req(port, "POST", "/topics/grades/messages", body=b'{"body":"x"}', headers=auth("tok-nobody-00000"))
        check(g, "unknown token -> 401", st == 401, f"status {st}")
        st, h, body = publish_http(port, "news", "tok-teacher-0001", "x")
        check(g, "token for another topic -> 403", st == 403, f"status {st}")
        st, h, body = publish_http(port, "news", T, "x")
        check(g, "root token publishes to news -> 202 (its own topic)", st == 202, f"status {st}")
        big = b'{"body":"' + b"a" * (1 << 20) + b'"}'
        try:
            st, h, body = http_req(port, "POST", "/topics/grades/messages", body=big, headers=auth(T), timeout=30)
            check(g, "more than 1 MiB -> 413", st == 413, f"status {st}")
        except OSError as e:
            check(g, "more than 1 MiB -> 413", False, f"connection error {e}")
        st, h, body = http_req(port, "GET", "/topics/grades/messages", headers=auth(T))
        check(g, "wrong method (GET on publish path) -> 405 with Allow", st == 405 and "POST" in h.get("allow", ""),
              f"status {st} allow {h.get('allow')}")
        st, h, body = http_req(port, "POST", "/topics/bad.name/messages", body=b'{"body":"x"}', headers=auth(T))
        check(g, "bad topic name (dot) -> 400", st == 400, f"status {st}")
        check(g, "bad topic name created no folder", not os.path.exists(os.path.join(wd, "broker-data", "bad.name")))
        st, h, body = http_req(port, "POST", "/topics/" + "x" * 65 + "/messages", body=b'{"body":"x"}', headers=auth(T))
        check(g, "65-character topic name -> 400", st == 400, f"status {st}")
        st, h, body = http_req(port, "GET", "/nothing/here")
        check(g, "unknown path -> 404", st == 404, f"status {st}")
        st, h, body = http_req(port, "GET", "/topics")
        check(g, "GET /topics -> 200", st == 200, f"status {st}")
        # clients that go away in the middle of a request must not stop the broker
        partial = (b"POST /topics/grades/messages HTTP/1.1\r\nHost: x\r\nAuthorization: Bearer " + T.encode() +
                   b"\r\nContent-Type: application/json\r\nContent-Length: 500\r\n\r\n{\"body\":\"abc")
        for _ in range(50):
            try:
                raw_send(port, partial)
            except OSError:
                pass
        # streams that open and close at once
        for _ in range(50):
            try:
                s = socket.create_connection(("127.0.0.1", port), timeout=5)
                s.sendall(b"GET /topics/grades/stream HTTP/1.1\r\nHost: x\r\n\r\n")
                s.close()
            except OSError:
                pass
        time.sleep(0.5)
        check(g, "broker still running after 100 aborted connections", b.poll() is None)
        st, h, body = http_req(port, "GET", "/topics")
        check(g, "broker still answers after the aborted connections", st == 200, f"status {st}")
        st, h, body = publish_http(port, "grades", T, "after the aborts")
        check(g, "valid publish -> 202 with an id", st == 202 and b'"id"' in body, f"status {st} {body[:120]!r}")
        st, h, body = publish_http(port, "grades", "tok-teacher-0001", "by teacher")
        ok = st == 202
        check(g, "teacher token publishes to grades -> 202", ok, f"status {st}")
        if True:  # both brokers: a publisher that stops sending gets 408
            t0 = time.time()
            reply = raw_send(port, b"POST /topics/grades/messages HTTP/1.1\r\nHost: x\r\nAuthorization: Bearer " + T.encode() +
                             b"\r\nContent-Type: application/json\r\nContent-Length: 100\r\n\r\n", wait_for_reply=True, reply_timeout=45)
            check(g, f"slow body is answered 408 after about 30 s ({kind})", b" 408 " in reply.split(b"\r\n", 1)[0] and 25 < time.time() - t0 < 45,
                  f"reply {reply[:40]!r}")
        # two brokers on one port: the second must end with exit code 1
        b2 = subprocess.Popen(broker_args(kind, "http", port), cwd=wd,
                              stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        PROCS.append(b2)
        try:
            rc2 = b2.wait(timeout=40)
        except subprocess.TimeoutExpired:
            rc2 = None
            b2.kill()
        check(g, "second broker on a busy port exits with code 1", rc2 == 1, f"exit {rc2}")
        # Ctrl+C: exit 0 with a log line
        rc = stop(b, signal.SIGINT)
        check(g, "Ctrl+C (SIGINT) stops the broker with exit code 0", rc == 0, f"exit {rc}")
    finally:
        stop(b, SIGKILL_SIG, 5)


# ---------------------------------------------------------------- two publishers into one topic

def phase_multi(kind, proto):
    print(f"== two publishers into one topic, {kind} broker, {proto}", flush=True)
    g = f"multi-{kind}-{proto}"
    wd = fresh_dir("multi", kind, proto)
    admin(kind, proto, wd, "publishers", "add", "teacher", "grades,news", "tok-teacher-0001")
    admin(kind, proto, wd, "publishers", "add", "phone", "news", "tok-phone-00001")
    port = free_port()
    b = start_broker(kind, proto, wd, port)
    url = client_url("go", proto, port)
    try:
        if proto == "http":
            sub_out = os.path.join(wd, "sub.txt")
            sub = start_client("go", "sub", proto, [url, "news"], sub_out)
            time.sleep(1.5)

            def pub(sender, tok):
                for i in range(30):
                    st, _, _ = publish_http(port, "news", tok, f"{sender} {i}")
                    if st != 202:
                        print("   publish status", st, flush=True)

            ts = [threading.Thread(target=pub, args=("teacher", "tok-teacher-0001")),
                  threading.Thread(target=pub, args=("phone", "tok-phone-00001"))]
            for t in ts:
                t.start()
            for t in ts:
                t.join()
            lines = wait_lines(sub_out, 60, "[news] ", timeout=20)
            stop(sub, signal.SIGTERM, 5)
        else:
            sub_out = os.path.join(wd, "sub.txt")
            sub = start_client("go", "sub", proto, [url, "news"], sub_out)
            time.sleep(1.5)
            results = {}

            def pub(sender, tok):
                results[sender] = publish_cli("go", proto, url, "news", sender, tok,
                                              [f"{sender} {i}" for i in range(30)])

            ts = [threading.Thread(target=pub, args=("teacher", "tok-teacher-0001")),
                  threading.Thread(target=pub, args=("phone", "tok-phone-00001"))]
            for t in ts:
                t.start()
            for t in ts:
                t.join()
            for k, (rc, out) in results.items():
                if rc != 0:
                    print("   publisher", k, "exit", rc, out[-300:], flush=True)
            lines = wait_lines(sub_out, 60, "[news] ", timeout=20)
            stop(sub, signal.SIGTERM, 5)
        check(g, "one subscriber received all 60 messages", len(lines) == 60, f"got {len(lines)}")
        for sender in ("teacher", "phone"):
            seq = [int(re.search(rf"\] {sender}: {sender} (\d+)$", ln).group(1)) for ln in lines if re.search(rf"\] {sender}: {sender} \d+$", ln)]
            check(g, f"{sender}'s 30 messages arrive in the order sent", seq == list(range(30)), f"{seq[:12]}...")
        ids = journal_ids(wd, "news")
        check(g, "stored ids are 1..60 with no gaps and no duplicates",
              ids is not None and sorted(ids) == list(range(1, 61)) and len(set(ids)) == 60,
              f"journal has {0 if ids is None else len(ids)} lines")
    finally:
        stop(b, signal.SIGINT, 10)


# ---------------------------------------------------------------- accounts (HTTP, direct API)

def phase_account_api(kind):
    print(f"== subscriber account, HTTP API, {kind} broker", flush=True)
    g = f"acct-api-{kind}"
    wd = fresh_dir("acct-api", kind)
    admin(kind, "http", wd, "publishers", "add", "teacher", "grades", "tok-teacher-0001")
    admin(kind, "http", wd, "subscribers", "add", "alice", "grades", "tok-alice-000001")
    port = free_port()
    b = start_broker(kind, "http", wd, port)
    A = "tok-alice-000001"
    try:
        for i in range(1, 4):
            publish_http(port, "grades", "tok-teacher-0001", f"old {i}")
        # first start follows from the newest id: nothing old is sent
        conn = http.client.HTTPConnection("127.0.0.1", port, timeout=5)
        conn.request("GET", "/topics/grades/stream", headers={"Authorization": f"Bearer {A}"})
        r1 = conn.getresponse()
        check(g, "account stream answers 200 with X-Account", r1.status == 200 and r1.getheader("X-Account") == "alice",
              f"status {r1.status} x-account {r1.getheader('X-Account')}")
        publish_http(port, "grades", "tok-teacher-0001", "live 4")
        publish_http(port, "grades", "tok-teacher-0001", "live 5")
        got = [next_msg(r1)["id"], next_msg(r1)["id"]]
        check(g, "first start gets only the messages after it (4, 5)", got == [4, 5], f"got {got}")
        st, _, _ = http_req(port, "POST", "/topics/grades/ack", body=b'{"id":5}', headers=auth(A))
        check(g, "ack id 5 -> 204", st == 204, f"status {st}")
        conn.close()
        for i in range(6, 8):
            publish_http(port, "grades", "tok-teacher-0001", f"away {i}")
        conn = http.client.HTTPConnection("127.0.0.1", port, timeout=5)
        conn.request("GET", "/topics/grades/stream", headers={"Authorization": f"Bearer {A}"})
        r2 = conn.getresponse()
        check(g, "X-Resume-After is 5 on the second start", r2.getheader("X-Resume-After") == "5", f"header {r2.getheader('X-Resume-After')}")
        got = [next_msg(r2)["id"], next_msg(r2)["id"]]
        check(g, "second start replays the missed messages (6, 7) first", got == [6, 7], f"got {got}")
        conn.close()
        st, _, _ = http_req(port, "POST", "/topics/grades/ack", body=b'{"id":7}', headers=auth(A))
        st2, _, _ = http_req(port, "POST", "/topics/grades/ack", body=b'{"id":3}', headers=auth(A))
        check(g, "ack 7 then a late ack 3 -> both 204", st == 204 and st2 == 204, f"{st} {st2}")
        time.sleep(0.3)
        pos = os.path.join(wd, "broker-data", ".positions", "alice.json")
        stored = json.load(open(pos)) if os.path.exists(pos) else {}
        gp = stored.get("grades")
        gp = gp.get("id") if isinstance(gp, dict) else gp
        check(g, "position file keeps 7 (never moves back)", gp == 7, f"file {stored}")
        st, h, _ = http_req(port, "GET", "/topics/grades/stream", headers={"Authorization": "Bearer tok-nobody-00000"})
        check(g, "unknown account token -> 401", st == 401, f"status {st}")
        st, h, _ = http_req(port, "GET", "/topics/news/stream", headers=auth(A))
        check(g, "account on a topic outside its list -> 403", st == 403, f"status {st}")
        rc, out = admin(kind, "http", wd, "subscribers", "rewind", "alice", "grades", "4")
        check(g, "admin rewind alice grades 4 while the broker runs", rc == 0, out)
        conn = http.client.HTTPConnection("127.0.0.1", port, timeout=5)
        conn.request("GET", "/topics/grades/stream", headers={"Authorization": f"Bearer {A}"})
        r3 = conn.getresponse()
        got = [next_msg(r3)["id"] for _ in range(3)]
        check(g, "after rewind 4 the account gets 5, 6, 7", got == [5, 6, 7], f"got {got}")
        conn.close()
        rc, out = admin(kind, "http", wd, "subscribers", "reset", "alice", "grades")
        check(g, "admin reset alice grades while the broker runs", rc == 0, out)
        conn = http.client.HTTPConnection("127.0.0.1", port, timeout=5)
        conn.request("GET", "/topics/grades/stream", headers={"Authorization": f"Bearer {A}"})
        r4 = conn.getresponse()
        publish_http(port, "grades", "tok-teacher-0001", "after reset 8")
        first = next_msg(r4)["id"]
        check(g, "after reset the account starts from the newest (first id 8)", first == 8, f"first {first}")
        conn.close()
    finally:
        stop(b, signal.SIGINT, 10)


# ---------------------------------------------------------------- accounts with real clients

def phase_accounts_matrix(broker_kind, proto, client_lang):
    g = f"acct-{broker_kind}-{proto}-client-{client_lang}"
    print(f"== account with real clients: {broker_kind} broker, {proto}, {client_lang} client", flush=True)
    wd = fresh_dir("matrix", broker_kind, proto, client_lang)
    admin(broker_kind, proto, wd, "publishers", "add", "teacher", "grades", "tok-teacher-0001")
    admin(broker_kind, proto, wd, "subscribers", "add", "alice", "grades", "tok-alice-000001")
    port = free_port()
    b = start_broker(broker_kind, proto, wd, port)
    url = client_url(client_lang, proto, port)
    T, A = "tok-teacher-0001", "tok-alice-000001"
    try:
        out1 = os.path.join(wd, "sub1.txt")
        sub = start_client(client_lang, "sub", proto, [url, "grades", "-", A], out1)
        time.sleep(2.0)
        rc, o = publish_cli(client_lang, proto, url, "grades", "teacher", T, ["one", "two", "three"])
        check(g, "publisher sends three messages", rc == 0, o[-200:])
        got = wait_lines(out1, 3, "[grades] ")
        check(g, "account client prints the three live messages", got == ["[grades] teacher: one", "[grades] teacher: two", "[grades] teacher: three"],
              f"got {got}")
        stop(sub, signal.SIGTERM, 5)
        rc, o = publish_cli(client_lang, proto, url, "grades", "teacher", T, ["four", "five"])
        out2 = os.path.join(wd, "sub2.txt")
        sub = start_client(client_lang, "sub", proto, [url, "grades", "-", A], out2)
        got = wait_lines(out2, 2, "[grades] ")
        check(g, "account client resumes and prints the two missed messages", got == ["[grades] teacher: four", "[grades] teacher: five"],
              f"got {got}")
        time.sleep(0.8)
        pos = os.path.join(wd, "broker-data", ".positions", "alice.json")
        stored = json.load(open(pos)) if os.path.exists(pos) else {}
        grades_pos = stored.get("grades")
        if isinstance(grades_pos, dict):
            grades_pos = grades_pos.get("id")
        check(g, "broker stored position 5 for alice", grades_pos == 5, f"file {stored}")
        stop(sub, signal.SIGTERM, 5)
        # broker restart keeps the position: one message published while the broker is down comes back
        stop(b, signal.SIGINT, 15)
        b = start_broker(broker_kind, proto, wd, port, log_name="broker2.log")
        rc, o = publish_cli(client_lang, proto, url, "grades", "teacher", T, ["six"])
        out3 = os.path.join(wd, "sub3.txt")
        sub = start_client(client_lang, "sub", proto, [url, "grades", "-", A], out3)
        got = wait_lines(out3, 1, "[grades] ")
        check(g, "after a broker restart the account still gets message six", got == ["[grades] teacher: six"], f"got {got}")
        stop(sub, signal.SIGTERM, 5)
    finally:
        stop(b, signal.SIGINT, 10)


# ---------------------------------------------------------------- a stalled subscriber

def phase_slow(kind, proto):
    """One subscriber is stopped (SIGSTOP) while 300 messages of 30 KB arrive; the other must get all 300."""
    g = f"slow-{kind}-{proto}"
    print(f"== stalled subscriber, {kind} broker, {proto}", flush=True)
    wd = fresh_dir("slow", kind, proto)
    admin(kind, proto, wd, "publishers", "add", "teacher", "grades", "tok-teacher-0001")
    port = free_port()
    b = start_broker(kind, proto, wd, port)
    lang = "go"
    url = client_url(lang, proto, port)
    try:
        fast_out = os.path.join(wd, "fast.txt")
        slow_out = os.path.join(wd, "slow.txt")
        fast = start_client(lang, "sub", proto, [url, "grades"], fast_out)
        slow = start_client(lang, "sub", proto, [url, "grades"], slow_out)
        time.sleep(2.0)
        suspend(slow.pid)
        payload = ["x" * 30000 + f" {i}" for i in range(300)]
        rc, o = publish_cli(lang, proto, url, "grades", "teacher", "tok-teacher-0001", payload)
        check(g, "300 messages of 30 KB were published", rc == 0, o[-200:])
        fast_lines = wait_lines(fast_out, 300, "[grades] ", timeout=60)
        check(g, "the subscriber that keeps reading gets all 300", len(fast_lines) == 300, f"got {len(fast_lines)}")
        suspend(slow.pid, resume=True)
        time.sleep(3)
        slow_lines = read_lines(slow_out, "[grades] ")
        print(f"   (stalled subscriber printed {len(slow_lines)} of 300 after it resumed; informational)", flush=True)
        check(g, "broker still answers after the stall", b.poll() is None and port_open(port))
        stop(fast, signal.SIGTERM, 5)
        stop(slow, signal.SIGTERM, 5)
    finally:
        stop(b, signal.SIGINT, 10)



# ---------------------------------------------------------------- topic creation and ownership

def read_text(*parts):
    path = os.path.join(*parts)
    return open(path, encoding="utf-8").read() if os.path.exists(path) else None


def phase_create(kind, proto):
    """A publisher whose line lists "*" creates a topic by publishing to it, and owns it."""
    g = f"create-{kind}-{proto}"
    print(f"== topic creation and ownership, {kind} broker, {proto}", flush=True)
    wd = fresh_dir("create", kind, proto)
    lang = "go"
    admin(kind, proto, wd, "publishers", "add", "teacher", "grades", "tok-teacher-0001")
    admin(kind, proto, wd, "publishers", "add", "ana", "*", "tok-ana-000001")
    admin(kind, proto, wd, "publishers", "add", "carol", "*", "tok-carol-00001")
    admin(kind, proto, wd, "publishers", "add", "dan", "*", "tok-dan-0000001")
    admin(kind, proto, wd, "publishers", "add", "phone", "news", "tok-phone-00001")
    T, A, C, D, P = "tok-teacher-0001", "tok-ana-000001", "tok-carol-00001", "tok-dan-0000001", "tok-phone-00001"
    port = free_port()
    b = start_broker(kind, proto, wd, port)
    url = client_url(lang, proto, port)
    data = lambda *p: os.path.join(wd, "broker-data", *p)
    try:
        if proto == "http":
            def code(tok, topic, body="x"):
                return publish_http(port, topic, tok, body)[0]

            check(g, "ana (*) creates sports -> 202", code(A, "sports") == 202)
            check(g, "the owner file of sports names ana", (read_text(data("sports", "owner.txt")) or "").strip() == "ana")
            check(g, "ana publishes again to its own sports -> 202", code(A, "sports") == 202)
            check(g, "teacher, not listed for sports, -> 403", code(T, "sports") == 403)
            check(g, "carol (*) cannot publish to ana's sports -> 403", code(C, "sports") == 403)
            check(g, "teacher, listed for grades, creates grades -> 202", code(T, "grades") == 202)
            check(g, "a topic created through a listed name has no owner", not os.path.exists(data("grades", "owner.txt")))
            check(g, "ana (*) cannot take the existing grades -> 403", code(A, "grades") == 403)
            check(g, "phone (listed for news only) cannot create bulletin -> 403", code(P, "bulletin") == 403)
            check(g, "no folder was made for the refused bulletin", not os.path.exists(data("bulletin")))
            check(g, "ana, empty body on a new name -> 400 and no folder", code(A, "ghost", "") == 400 and not os.path.exists(data("ghost")))
            check(g, "ana, invalid name (dot) -> 400 and no folder", code(A, "bad.name") == 400 and not os.path.exists(data("bad.name")))
            check(g, "unknown token on a new name -> 401 and no folder", code("tok-nobody-00000", "nosuch") == 401 and not os.path.exists(data("nosuch")))
            check(g, "phone creates news (listed) -> 202", code(P, "news") == 202)
            check(g, "ana (*) cannot publish to news, which exists and is not hers -> 403", code(A, "news") == 403)
            res = {}
            def race(name, tok):
                res[name] = publish_http(port, "raceone", tok, "race")[0]
            ts = [threading.Thread(target=race, args=("carol", C)), threading.Thread(target=race, args=("dan", D))]
            for t in ts:
                t.start()
            for t in ts:
                t.join()
            check(g, "carol and dan race for raceone: one 202, one 403", sorted(res.values()) == [202, 403], f"{res}")
            winner = (read_text(data("raceone", "owner.txt")) or "").strip()
            check(g, "the race winner is the owner of raceone", winner in ("carol", "dan") and res.get(winner) == 202, f"owner {winner!r} {res}")
            stop(b, signal.SIGINT, 15)
            b = start_broker(kind, proto, wd, port, log_name="broker2.log")
            check(g, "after a restart ana still owns sports -> 202", code(A, "sports") == 202)
            check(g, "after a restart teacher is still refused on sports -> 403", code(T, "sports") == 403)
            check(g, "after a restart the race winner still owns raceone", code(C if winner == "carol" else D, "raceone") == 202)
            rc, out = admin(kind, proto, wd, "publishers", "rotate", "ana")
            new = re.search(r"tok-[0-9a-f]{32}", out)
            check(g, "rotate ana prints a new token", rc == 0 and new is not None, out)
            check(g, "after the rotation the old token of ana -> 401 at the next publish", code(A, "sports") == 401)
            check(g, "the new token of ana is still the owner's -> 202", new is not None and code(new.group(0), "sports") == 202)
        else:
            def pub(tok, sender, topic, text="x"):
                rc, out = publish_cli(lang, proto, url, topic, sender, tok, [text])
                return rc == 0 and "Published id=" in out  # a refused publish prints "RPC error:"

            check(g, "ana (*) creates gsports over gRPC -> published", pub(A, "ana", "gsports"))
            check(g, "the owner file of gsports names ana", (read_text(data("gsports", "owner.txt")) or "").strip() == "ana")
            check(g, "teacher, not listed for gsports -> refused", not pub(T, "teacher", "gsports"))
            check(g, "carol (*) cannot publish to ana's gsports -> refused", not pub(C, "carol", "gsports"))
            check(g, "ana publishes again to gsports -> published", pub(A, "ana", "gsports"))
            check(g, "phone cannot create gbulletin -> refused, no folder", (not pub(P, "phone", "gbulletin")) and not os.path.exists(data("gbulletin")))
            stop(b, signal.SIGINT, 15)
            b = start_broker(kind, proto, wd, port, log_name="broker2.log")
            check(g, "after a restart ana still owns gsports -> published", pub(A, "ana", "gsports"))
            check(g, "after a restart teacher is still refused on gsports", not pub(T, "teacher", "gsports"))
    finally:
        stop(b, signal.SIGINT, 10)


# ---------------------------------------------------------------- hashing and older plain-text files

def phase_hashing(kind):
    """The file written by the gRPC broker's admin (a separate copy of the code) is read by the HTTP broker; a
    plain-text line still works; "hash" converts it; a malformed line does not stop the others."""
    g = f"hash-{kind}"
    print(f"== hashed secrets, {kind} broker (file written by the gRPC admin)", flush=True)
    wd = fresh_dir("hashing", kind)
    admin(kind, "grpc", wd, "publishers", "add", "ana", "grades,news", "tok-ana-000001")
    admin(kind, "grpc", wd, "subscribers", "add", "alice", "grades", "sub-alice-000001")
    tk = os.path.join(wd, "tokens.txt")
    with open(tk, "a", encoding="utf-8") as f:
        f.write("tok-legacy-0001 legacy grades\n")          # an older, plain-text line
    with open(os.path.join(wd, "subscribers.txt"), "a", encoding="utf-8") as f:
        f.write("sub-old-0000001 bob grades\n")
    stored = open(tk, encoding="utf-8").read()
    check(g, "the gRPC admin stored ana's token as a hash", "tok-ana-000001" not in stored and "pbkdf2-sha256$600000$" in stored)
    port = free_port()
    b = start_broker(kind, "http", wd, port)
    try:
        check(g, "a token hashed by the gRPC admin is accepted -> 202", publish_http(port, "grades", "tok-ana-000001", "h1")[0] == 202)
        check(g, "a plain-text token from an older file is accepted -> 202", publish_http(port, "grades", "tok-legacy-0001", "p1")[0] == 202)
        st, h, _ = publish_http(port, "news", "tok-ana-000001", "h2")
        check(g, "the hashed token of ana still has its topics -> 202 on news", st == 202, f"status {st}")
        st, h = stream_head(port, "sub-alice-000001")
        check(g, "a subscriber account hashed by the gRPC admin reads -> 200 with X-Account", st == 200 and h.get("x-account") == "alice", f"status {st}")
        st, h = stream_head(port, "sub-alice-00000X")
        check(g, "a wrong account token -> 401", st == 401, f"status {st}")
        log = read_lines(os.path.join(wd, "broker.log"))
        check(g, "the broker warns about plain-text tokens", any("plain" in ln.lower() for ln in log), f"{len(log)} log lines")
        rc, out = admin(kind, "http", wd, "publishers", "hash")
        check(g, "publishers hash converts the one plain-text token", rc == 0 and "1 publisher token(s) stored as hashes" in out, out)
        rc, out = admin(kind, "http", wd, "subscribers", "hash")
        check(g, "subscribers hash converts the one plain-text secret", rc == 0 and "1 subscriber secret(s) stored as hashes" in out, out)
        stored = open(tk, encoding="utf-8").read()
        check(g, "after hash the legacy token is not in the file", "tok-legacy-0001" not in stored)
        check(g, "after hash the legacy token still works -> 202", publish_http(port, "grades", "tok-legacy-0001", "p2")[0] == 202)
        st, h = stream_head(port, "sub-old-0000001")
        check(g, "after hash the old account secret still works -> 200", st == 200 and h.get("x-account") == "bob", f"status {st}")
        with open(tk, "a", encoding="utf-8") as f:
            f.write("pbkdf2-sha256$oops$x broken grades\n")
        check(g, "a malformed hash line does not stop the others -> 202", publish_http(port, "grades", "tok-ana-000001", "h3")[0] == 202)
        check(g, "the malformed line never matches -> 401 for any other token", publish_http(port, "grades", "tok-broken-0001", "h4")[0] == 401)
    finally:
        stop(b, signal.SIGINT, 10)


# ---------------------------------------------------------------- subscriber accounts with "*"

def wait_for(pred, timeout=20.0, step=0.2):
    deadline = time.time() + timeout
    while time.time() < deadline:
        if pred():
            return True
        time.sleep(step)
    return pred()


def delivered(path):
    """The messages a subscriber printed, per topic, in the order printed: "[topic] sender: body"."""
    out = {}
    for ln in read_lines(path):
        m = re.match(r"^\[([^\]]+)\] [^:]+: (.*)$", ln)
        if m:
            out.setdefault(m.group(1), []).append(m.group(2))
    return out


def phase_wildcard(kind, proto):
    """A subscriber account with "*" follows every topic, including topics created later. Closed and
    started again, it logs in and receives what it missed on every topic: in order, once, and the files
    of the broker stay right. A refused account token ends the subscriber with a clear message."""
    g = f"wild-{kind}-{proto}"
    print(f"== subscriber accounts with *, {kind} broker, {proto}", flush=True)
    wd = fresh_dir("wild", kind, proto)
    lang = "go"
    admin(kind, proto, wd, "publishers", "add", "teacher", "grades,news,*", "tok-teacher-0001")
    admin(kind, proto, wd, "subscribers", "add", "bob", "*", "sub-bob-000001")
    admin(kind, proto, wd, "subscribers", "add", "alice", "grades", "sub-alice-000001")
    T, B, A = "tok-teacher-0001", "sub-bob-000001", "sub-alice-000001"
    port = free_port()
    b = start_broker(kind, proto, wd, port)
    url = client_url(lang, proto, port)
    positions = lambda: (json.load(open(os.path.join(wd, "broker-data", ".positions", "bob.json")))
                         if os.path.exists(os.path.join(wd, "broker-data", ".positions", "bob.json")) else {})

    def pub(topic, text):
        if proto == "http":
            return publish_http(port, topic, T, text)[0] == 202
        rc, out = publish_cli(lang, proto, url, topic, "teacher", T, [text])
        return rc == 0 and "Published id=" in out

    def client(args, name):
        return start_client(lang, "sub", proto, [url] + args, os.path.join(wd, name)), os.path.join(wd, name)

    procs = []
    try:
        check(g, "two messages are published before anyone logs in", pub("grades", "old-1") and pub("grades", "old-2"))
        # alice logs in first, on grades only, and is closed before the next messages
        pa, alice1 = client(["grades", "-", A], "alice1.txt")
        procs.append(pa)
        wait_for(lambda: any(ln.startswith('Account "alice"') for ln in read_lines(alice1)))
        stop(pa, signal.SIGTERM, 5)
        # bob logs in with "*"
        pb, bob1 = client(["*", "-", B], "bob1.txt")
        procs.append(pb)
        check(g, "bob (*) logs in and follows every topic",
              wait_for(lambda: any("Following every topic" in ln for ln in read_lines(bob1))) and
              wait_for(lambda: any(ln.startswith('Account "bob" on topic=grades') for ln in read_lines(bob1))))
        check(g, "bob's first login starts from now: the old messages are not sent",
              not any("old-" in ln for ln in read_lines(bob1)))
        check(g, "a live message on grades reaches bob", pub("grades", "live-3") and
              wait_for(lambda: delivered(bob1).get("grades") == ["live-3"]))
        check(g, "a topic created later (news) is followed live", pub("news", "n-1") and
              wait_for(lambda: delivered(bob1).get("news") == ["n-1"]))
        check(g, "a topic created by * (sports) is followed live", pub("sports", "sp-1") and
              wait_for(lambda: delivered(bob1).get("sports") == ["sp-1"]))
        check(g, "the positions file holds bob's acknowledged ids",
              wait_for(lambda: positions() == {"grades": 3, "news": 1, "sports": 1}), f"{positions()}")
        stop(pb, signal.SIGTERM, 5)
        procs.remove(pb)
        # bob is away: messages on the old topics, and two topics that did not exist before
        for topic, text in (("grades", "g-4"), ("news", "n-2"), ("sports", "sp-2"), ("weather", "w-1")):
            check(g, f"while bob is away: {topic} {text} is published", pub(topic, text))
        pb2, bob2 = client(["*", "-", B], "bob2.txt")
        procs.append(pb2)
        expected = {"grades": ["g-4"], "news": ["n-2"], "sports": ["sp-2"], "weather": ["w-1"]}
        got_all = wait_for(lambda: delivered(bob2) == expected, timeout=25)
        check(g, "after the login bob gets every missed message on every topic, in order, once",
              got_all, f"got {delivered(bob2)}")
        check(g, "the positions moved to the newest id of every topic",
              wait_for(lambda: positions() == {"grades": 4, "news": 2, "sports": 2, "weather": 1}), f"{positions()}")
        for topic, count in (("grades", 4), ("news", 2), ("sports", 2), ("weather", 1)):
            ids = journal_ids(wd, topic)
            check(g, f"the message log of {topic} holds ids 1..{count} with no gap", ids == list(range(1, count + 1)), f"{ids}")
        stop(pb2, signal.SIGTERM, 5)
        procs.remove(pb2)
        # alice is still on grades only: she gets what she missed, and a clear 403 for news
        check(g, "while alice is away, grades gets live-5 and g-6",
              pub("grades", "live-5") and pub("grades", "g-6"))
        pa2, alice2 = client(["grades", "-", A], "alice2.txt")
        procs.append(pa2)
        check(g, "alice gets exactly the grades messages she missed (live-3, g-4, live-5, g-6), in order",
              wait_for(lambda: delivered(alice2).get("grades") == ["live-3", "g-4", "live-5", "g-6"]), f"got {delivered(alice2)}")
        stop(pa2, signal.SIGTERM, 5)
        procs.remove(pa2)
        pa3, alice3 = client(["*", "-", A], "alice3.txt")
        procs.append(pa3)
        check(g, "alice with * is refused news clearly (403) and keeps her grades",
              wait_for(lambda: any("may not read topic=news" in ln for ln in read_lines(alice3))))
        stop(pa3, signal.SIGTERM, 5)
        procs.remove(pa3)
        # a refused token ends the subscriber with a message and exit code 1
        pbad, bad = client(["grades", "-", "sub-nobody-00000"], "bad.txt")
        rc = None
        for _ in range(75):
            rc = pbad.poll()
            if rc is not None:
                break
            time.sleep(0.2)
        text = "\n".join(read_lines(bad))
        check(g, "an unknown account token: login refused, exit code 1, and the way to fix it",
              rc == 1 and "Login refused" in text and "subscribers add" in text, f"rc={rc} {text[:160]}")
        # the admin files keep their hashed secrets
        subs = open(os.path.join(wd, "subscribers.txt"), encoding="utf-8").read()
        check(g, "subscribers.txt keeps hashed secrets for bob and alice",
              "sub-bob-000001" not in subs and "sub-alice-000001" not in subs and subs.count("pbkdf2-sha256$600000$") == 2)
    finally:
        for p in procs:
            stop(p, signal.SIGTERM, 3)
        stop(b, signal.SIGINT, 10)



# ---------------------------------------------------------------- the shell of the publisher and the subscriber

def run_shell(role, proto, url, args, lines, env=None):
    """Runs the publisher or the subscriber shell with the lines as its commands; returns what it printed."""
    e = dict(os.environ)
    e.update(env or {})
    r = subprocess.run(client_bin("go", role, proto) + [url] + args, input="\n".join(lines) + "\n", capture_output=True,
                       text=True, timeout=120, env=e)
    return r.returncode, r.stdout + r.stderr


def start_shell(role, proto, url, args, out_path, cwd):
    f = open(out_path, "ab")
    p = subprocess.Popen(client_bin("go", role, proto) + [url] + args, stdout=f, stderr=subprocess.STDOUT, stdin=subprocess.PIPE,
                         cwd=cwd, creationflags=NEWGROUP)
    PROCS.append(p)
    return p


def send_line(p, text):
    p.stdin.write((text + "\n").encode("utf-8"))
    p.stdin.flush()


def file_has(path, text):
    try:
        with open(path, encoding="utf-8", errors="replace") as f:
            return text in f.read()
    except OSError:
        return False


def phase_shell(kind, proto):
    """The commands of the publisher and the subscriber: log in with a user name and a password,
    /publish <topic> "message", /use, /subscribe <topics>, and what is said when the broker refuses."""
    g = f"shell-{kind}-{proto}"
    print(f"== shell commands, {kind} broker, {proto}", flush=True)
    wd = fresh_dir("shell", kind, proto)
    admin(kind, proto, wd, "publishers", "add", "ana", "*", "ana-secret-01")
    admin(kind, proto, wd, "publishers", "add", "bob", "grades", "bob-secret-01")
    admin(kind, proto, wd, "subscribers", "add", "alice", "*", "alice-pass-01")
    admin(kind, proto, wd, "subscribers", "add", "carol", "*", "carol-pass-01")
    port = free_port()
    url = client_url("go", proto, port)
    b = start_broker(kind, proto, wd, port)
    try:
        bob = ["-user", "bob", "-password", "bob-secret-01"]
        rc, out = run_shell("pub", proto, url, bob, ['/publish grades "Lab 3 grades are online"', "/publish grades hello  world", "/use grades",
                                                      "a plain line", "/publish news nope", "/topics", "/whoami"])
        check(g, "publish with a quoted message -> #1 as bob", "Published grades #1 as bob" in out, out)
        check(g, "publish without quotes -> #2", "Published grades #2 as bob" in out, out)
        check(g, "/use <topic>, then a plain line is published -> #3", "Published grades #3 as bob" in out, out)
        check(g, "a topic the account may not publish to is refused and explained", "bob may not publish to news" in out and "publishers grant bob news" in out, out)
        check(g, "/topics lists the topic and its size", "grades" in out and "3 message(s)" in out, out)
        check(g, "the shell ends with exit code 0", rc == 0, f"rc={rc}")
        ids = journal_ids(wd, "grades")
        check(g, "the stored messages are 1, 2, 3 (the quotes are not part of the text)", ids == [1, 2, 3], str(ids))
        check(g, "the quoted text was stored without its quotes", file_has(os.path.join(wd, "broker-data", "grades", "messages.journal"), "Lab 3 grades are online") and not file_has(os.path.join(wd, "broker-data", "grades", "messages.journal"), '\\"Lab 3'))

        rc, out = run_shell("pub", proto, url, [], ["/publish grades x", "/login bob wrong-password", "/publish grades y", "/publish grades z", "/whoami"])
        check(g, "not logged in: asked to log in first", "Log in first" in out, out)
        check(g, "a wrong password is refused and the shell goes on", "Login refused" in out and rc == 0, out)
        check(g, "after a refusal the login is forgotten", out.count("Log in first") >= 2 and "Not logged in" in out, out)

        rc, out = run_shell("pub", proto, url, ["-user", "mallory", "-password", "ana-secret-01"], ["/publish zeta first by wildcard"])
        check(g, "a password with another user name: the broker's account is named", 'belongs to the account "ana", not "mallory"' in out, out)
        check(g, "an account with * creates a new topic -> zeta #1 as ana", "Published zeta #1 as ana" in out, out)

        rc, out = run_shell("pub", proto, url, [], ["/publish zeta from the environment"], env={"LAB4_USER": "ana", "LAB4_PASSWORD": "ana-secret-01"})
        check(g, "LAB4_USER and LAB4_PASSWORD log in without options", "Published zeta #2 as ana" in out, out)
        rc, out = run_shell("pub", proto, url, ["grades", "bob", "bob-secret-01"], ["old form line"])
        check(g, "the older form (topic, sender, token) still works", ("202" in out and "Accepted" in out) or "Published id=" in out, out)

        # subscribers: one account follows two topics, a wrong password does not end the shell
        sub1 = start_shell("sub", proto, url, [], os.path.join(wd, "alice.out"), wd)
        send_line(sub1, "/login alice alice-pass-01")
        send_line(sub1, "/subscribe grades,news")
        sub2 = start_shell("sub", proto, url, [], os.path.join(wd, "wrong.out"), wd)
        send_line(sub2, "/login alice nope-nope-nope")
        send_line(sub2, "/subscribe grades")
        sub3 = start_shell("sub", proto, url, [], os.path.join(wd, "star.out"), wd)
        send_line(sub3, "/login carol carol-pass-01")
        send_line(sub3, "/subscribe *")
        check(g, "the account follows both topics", wait_for(lambda: file_has(os.path.join(wd, "alice.out"), "topic=news") and file_has(os.path.join(wd, "alice.out"), "topic=grades"), 20))
        check(g, "a wrong password for a subscriber is refused", wait_for(lambda: file_has(os.path.join(wd, "wrong.out"), "Login refused"), 20))
        check(g, "... and the shell is still running", sub2.poll() is None)
        send_line(sub2, "/login alice alice-pass-01")
        send_line(sub2, "/subscribe grades")
        check(g, "... a new login works at once", wait_for(lambda: file_has(os.path.join(wd, "wrong.out"), 'Account "alice"'), 20))
        check(g, "an account follows * (every topic)", wait_for(lambda: file_has(os.path.join(wd, "star.out"), "topic=grades"), 20))
        run_shell("pub", proto, url, ["-user", "bob", "-password", "bob-secret-01"], ["/publish grades live-one"])
        run_shell("pub", proto, url, ["-user", "ana", "-password", "ana-secret-01"], ["/publish news live-two", "/publish brandnew live-three"])
        check(g, "one subscriber got both topics: grades", wait_for(lambda: file_has(os.path.join(wd, "alice.out"), "[grades] bob: live-one"), 20))
        check(g, "one subscriber got both topics: news", wait_for(lambda: file_has(os.path.join(wd, "alice.out"), "[news] ana: live-two"), 20))
        check(g, "the second login got the message too", wait_for(lambda: file_has(os.path.join(wd, "wrong.out"), "[grades] bob: live-one"), 20))
        check(g, "* picks up a topic created later, and the account gets what it missed", wait_for(lambda: file_has(os.path.join(wd, "star.out"), "[brandnew] ana: live-three"), 20))
        send_line(sub1, "/quit")
        check(g, "/quit ends the subscriber shell", wait_for(lambda: sub1.poll() == 0, 10), f"rc={sub1.poll()}")
    finally:
        stop(b, signal.SIGINT, 10)


def phase_busyport(kind, proto):
    """A second broker started on a busy port, with the data folder of the running one, must
    refuse to start and must not touch that folder. Its recovery cuts a half-written last
    journal line off the file, so before this was fixed it damaged the files of the live broker."""
    print(f"== second broker on a busy port, {kind} broker, {proto}", flush=True)
    g = f"busyport-{kind}-{proto}"
    lang = "go"
    wd = fresh_dir("busyport", kind, proto)
    admin(kind, proto, wd, "publishers", "add", "teacher", "grades", "tok-teacher-0001")
    port = free_port()
    a = start_broker(kind, proto, wd, port)
    try:
        rc, out = publish_cli(lang, proto, client_url(lang, proto, port), "grades", "teacher", "tok-teacher-0001", ["first"])
        journal = os.path.join(wd, "broker-data", "grades", "messages.journal")
        check(g, "the first broker accepted a message into its journal", journal_ids(wd, "grades") == [1], f"{rc} {out} {journal_ids(wd, 'grades')}")
        # what a crash in the middle of a write leaves behind: a last line without its end
        with open(journal, "ab") as f:
            f.write(b'{"id":2,"topic":"grades","sender":"teacher","bod')
        with open(journal, "rb") as f:
            before = f.read()
        b = start_broker(kind, proto, wd, port, "second.log")
        try:
            rc2 = b.wait(30)
        except subprocess.TimeoutExpired:
            rc2 = None
        log = read_text(wd, "second.log") or ""
        check(g, "the second broker refuses the busy port and ends with an error", rc2 not in (None, 0), f"rc={rc2} {log[-300:]}")
        check(g, "it says that it cannot listen", "cannot listen" in log, log[-300:])
        with open(journal, "rb") as f:
            after = f.read()
        check(g, "the journal of the running broker is untouched (byte for byte)", after == before, f"{len(before)} -> {len(after)} bytes")
        check(g, "the first broker is still running", a.poll() is None and port_open(port))
    finally:
        stop(a)


def main():
    phases = sys.argv[1:] or ["admin", "robust", "multi", "slow", "accounts", "create", "hashing", "wildcard", "shell", "busyport"]
    os.makedirs(RUNS, exist_ok=True)
    t0 = time.time()
    try:
        if "admin" in phases:
            phase_admin()
        if "robust" in phases:
            for kind in BROKERS:
                phase_robust(kind)
        if "multi" in phases:
            for kind in BROKERS:
                for proto in ("http", "grpc"):
                    phase_multi(kind, proto)
        if "slow" in phases:
            for kind in BROKERS:
                for proto in ("http", "grpc"):
                    phase_slow(kind, proto)
        if "accounts" in phases:
            for kind in BROKERS:
                phase_account_api(kind)
            for broker_kind in BROKERS:
                for proto in ("http", "grpc"):
                    for client_lang in ("go",):
                        phase_accounts_matrix(broker_kind, proto, client_lang)
        if "create" in phases:
            for kind in BROKERS:
                for proto in ("http", "grpc"):
                    phase_create(kind, proto)
        if "hashing" in phases:
            for kind in BROKERS:
                phase_hashing(kind)
        if "wildcard" in phases:
            for kind in BROKERS:
                for proto in ("http", "grpc"):
                    phase_wildcard(kind, proto)
        if "shell" in phases:
            for kind in BROKERS:
                for proto in ("http", "grpc"):
                    phase_shell(kind, proto)
        if "busyport" in phases:
            for kind in BROKERS:
                for proto in ("http", "grpc"):
                    phase_busyport(kind, proto)
    finally:
        for p in PROCS:
            stop(p, SIGKILL_SIG, 3)
    passed = sum(1 for r in RESULTS if r[2])
    failed = [r for r in RESULTS if not r[2]]
    print(f"\nSUMMARY: {passed} passed, {len(failed)} failed, {len(RESULTS)} checks, {time.time() - t0:.0f} s", flush=True)
    for grp, name, ok, detail in failed:
        print(f"  FAILED [{grp}] {name}: {detail}", flush=True)
    return 0 if not failed else 1


if __name__ == "__main__":
    sys.exit(main())
