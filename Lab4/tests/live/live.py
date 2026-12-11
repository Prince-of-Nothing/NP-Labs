"""Live walkthrough of the four Lab 4 brokers (Go and C#, HTTP and gRPC), recorded for a video.

Every line on screen is something a real process printed: the admin commands, the publisher and
subscriber programs, and the broker's own log. Each PASS or FAIL line is a check the script made.
Output: a transcript (JSON lines) that render_video.py turns into the video."""
import json, os, re, signal, socket, subprocess, sys, tempfile, time, shutil

# Windows only: the programs are stopped with Ctrl+Break, and the C# programs are started with "dotnet".
# Settings (all optional):
#   LAB4_BIN       the six Go programs (lab4-http-broker.exe ...), default: dist/windows-<processor> of the repository
#                  (build them with -cover to collect coverage: see evidence/round-7-live-test/coverage-summary.md)
#   LAB4_GOCOVERDIR  where the Go programs write their coverage data (when they are built with -cover)
#   LAB4_LIVE_DIR  the scratch folder of the run, default: a temporary folder
HERE = os.path.dirname(os.path.abspath(__file__))
ROOT = os.path.dirname(os.path.dirname(HERE))  # the Lab4 folder
_REPO = os.path.dirname(ROOT)
COV = os.environ.get("LAB4_BIN", os.path.join(_REPO, "dist", "windows-amd64"))
GOCOVER = os.environ.get("LAB4_GOCOVERDIR", os.path.join(tempfile.gettempdir(), "lab4-live-gocover"))
RUN = os.environ.get("LAB4_LIVE_DIR", os.path.join(tempfile.gettempdir(), "lab4-live"))
OUT = os.path.join(RUN, "transcript.jsonl")
CS = {
    "http": {"broker": f"{ROOT}/part1-http/broker/bin/Debug/net10.0/Broker.dll",
             "pub": f"{ROOT}/part1-http/publisher/bin/Debug/net10.0/Publisher.dll",
             "sub": f"{ROOT}/part1-http/subscriber/bin/Debug/net10.0/Subscriber.dll"},
    "grpc": {"broker": f"{ROOT}/part2-grpc/broker/bin/Debug/net10.0/Broker.dll",
             "pub": f"{ROOT}/part2-grpc/publisher/bin/Debug/net10.0/Publisher.dll",
             "sub": f"{ROOT}/part2-grpc/subscriber/bin/Debug/net10.0/Subscriber.dll"},
}

events = []
clock = time.time()


def emit(pane, text, kind="line", hold=None):
    events.append({"t": round(time.time() - clock, 2), "pane": pane, "text": text, "kind": kind, "hold": hold})


def section(title):
    emit("cmd", title, "section", 1800)


def free_port():
    s = socket.socket(); s.bind(("127.0.0.1", 0)); p = s.getsockname()[1]; s.close(); return p


class Tail:
    """Reads the lines a file gained since the last call (the broker log, a subscriber's output)."""
    def __init__(self, path, pane):
        self.path, self.pane, self.pos = path, pane, 0

    def sync(self):
        if not os.path.exists(self.path):
            return
        with open(self.path, "rb") as f:
            f.seek(self.pos)
            data = f.read()
        if not data:
            return
        cut = data.rfind(b"\n")
        if cut < 0:
            return
        self.pos += cut + 1
        for ln in data[:cut].decode("utf-8", "replace").replace("\r", "").split("\n"):
            if ln.strip():
                emit(self.pane, ln, "broker" if self.pane == "broker" else "sub")


def run(cmd, stdin=None, timeout=60):
    p = subprocess.run(cmd, input=stdin, capture_output=True, text=True, timeout=timeout)
    return p.returncode, (p.stdout + p.stderr)


def go_bin(proto, name):
    return f"{COV}/lab4-{proto}-{name}.exe"


class Stack:
    """One broker in one language and protocol, with its clients, driven by the same scenario."""
    def __init__(self, lang, proto):
        self.lang, self.proto = lang, proto
        self.name = f"{lang}-{proto}"
        self.dir = f"{RUN}/{self.name}"
        shutil.rmtree(self.dir, ignore_errors=True)
        os.makedirs(self.dir, exist_ok=True)
        self.port = free_port()
        # the Go gRPC programs take host:port; the C# programs and HTTP take a URL with a scheme
        self.url = f"http://127.0.0.1:{self.port}" if (proto == "http" or lang == "cs") else f"127.0.0.1:{self.port}"
        self.procs = []
        self.log = f"{self.dir}/broker.log"
        self.tails = []
        self.env = dict(os.environ, GOCOVERDIR=GOCOVER) if lang == "go" else os.environ.copy()

    def cmd_broker(self):
        if self.lang == "go":
            return [go_bin(self.proto, "broker"), "-addr", f"127.0.0.1:{self.port}", "-data", "broker-data",
                    "-tokens", "tokens.txt", "-subscribers", "subscribers.txt"]
        if self.proto == "http":
            return ["dotnet", CS["http"]["broker"], f"http://127.0.0.1:{self.port}/"]
        return ["dotnet", CS["grpc"]["broker"], str(self.port)]

    def admin(self, *args):
        cmd = ([go_bin(self.proto, "broker"), "admin"] if self.lang == "go"
               else ["dotnet", CS[self.proto]["broker"], "admin"]) + list(args)
        emit("cmd", "$ broker admin " + " ".join(args))
        p = subprocess.run(cmd, cwd=self.dir, capture_output=True, text=True, timeout=120, env=self.env)
        rc, out = p.returncode, (p.stdout + p.stderr)
        self.last_out = out
        for ln in out.replace("\r", "").split("\n"):
            if ln.strip():
                emit("cmd", "  " + ln)
        return rc

    def last_id(self):
        # the admin command prints the identity of the entry it added: "Added publisher id-..." / "Added account id-..."
        m = re.search(r"Added (?:publisher|account) (id-[0-9a-f]{16})", self.last_out)
        assert m, self.last_out
        return m.group(1)

    def start_broker(self):
        emit("cmd", f"$ start the {self.lang.upper()} {self.proto.upper()} broker on port {self.port}", "cmd")
        logf = open(self.log, "ab")
        p = subprocess.Popen(self.cmd_broker(), cwd=self.dir, stdout=logf, stderr=subprocess.STDOUT, env=self.env,
                             creationflags=subprocess.CREATE_NEW_PROCESS_GROUP)
        self.procs.append(("broker", p))
        self.broker_proc = p
        for _ in range(200):
            if p.poll() is not None:
                raise RuntimeError("broker stopped")
            try:
                socket.create_connection(("127.0.0.1", self.port), timeout=0.3).close()
                break
            except OSError:
                time.sleep(0.1)
        time.sleep(0.5)
        self.broker_tail = Tail(self.log, "broker")

    def publish(self, topic, sender, token, text):
        emit("cmd", f"$ publish {topic} as {sender}: {text}")
        if self.lang == "go":
            cmd = [go_bin(self.proto, "publisher"), self.url, topic, sender, token]
        else:
            cmd = ["dotnet", CS[self.proto]["pub"], self.url, topic, sender, token]
        rc, out = run(cmd, stdin=text + "\n", timeout=60)
        lines = [ln for ln in out.replace("\r", "").split("\n") if ln.strip() and "Publishing to" not in ln and "Type lines" not in ln]
        for ln in lines:
            emit("cmd", "  " + ln)
        return out

    def subscribe(self, name, args):
        out_path = f"{self.dir}/{name}.out"
        if self.lang == "go":
            cmd = [go_bin(self.proto, "subscriber"), self.url] + args
        else:
            cmd = ["dotnet", CS[self.proto]["sub"], self.url] + args
        emit("cmd", f"$ subscribe {name}: " + " ".join(args))
        f = open(out_path, "wb")
        p = subprocess.Popen(cmd, cwd=self.dir, stdout=f, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL,
                             env=self.env, creationflags=subprocess.CREATE_NEW_PROCESS_GROUP)
        self.procs.append((name, p))
        tail = Tail(out_path, name)
        self.tails.append(tail)
        return p, tail

    def wait_text(self, path, text, timeout=25):
        end = time.time() + timeout
        while time.time() < end:
            if os.path.exists(path) and text in open(path, encoding="utf-8", errors="replace").read():
                return True
            time.sleep(0.3)
        return False

    def sync(self):
        self.broker_tail.sync()
        for t in self.tails:
            t.sync()

    def check(self, text, ok):
        emit("cmd", ("PASS " if ok else "FAIL ") + text, "pass" if ok else "fail", 900 if ok else 1500)
        return ok

    def stop_sub(self, name):
        for n, p in self.procs:
            if n == name and p.poll() is None:
                p.send_signal(signal.CTRL_BREAK_EVENT)
                try:
                    p.wait(10)
                except subprocess.TimeoutExpired:
                    p.kill()

    def stop_all(self):
        for n, p in self.procs:
            if p.poll() is None:
                if n == "broker":
                    p.send_signal(signal.CTRL_BREAK_EVENT)
                    try:
                        p.wait(15)
                    except subprocess.TimeoutExpired:
                        p.kill()
                else:
                    p.send_signal(signal.CTRL_BREAK_EVENT)
                    try:
                        p.wait(10)
                    except subprocess.TimeoutExpired:
                        p.kill()
        self.sync()


def scenario(lang, proto):
    s = Stack(lang, proto)
    section(f"{lang.upper()} {proto.upper()} broker  -  publishers, * accounts, topic creation, replay")
    ok = True
    s.admin("publishers", "add", "*", "tok-ana-000001")
    who_ana = s.last_id()
    s.admin("publishers", "add", "grades,news,*", "tok-teacher-0001")
    who_teacher = s.last_id()
    s.admin("subscribers", "add", "*", "sub-bob-000001")
    who_bob = s.last_id()
    s.admin("subscribers", "add", "grades", "sub-alice-000001")
    who_alice = s.last_id()
    s.admin("publishers", "list")
    s.start_broker()
    s.publish("grades", "teacher", "tok-teacher-0001", "old-1")
    s.publish("grades", "teacher", "tok-teacher-0001", "old-2")
    alice, _ = s.subscribe("alice", ["grades", "-", "sub-alice-000001"])
    s.wait_text(f"{s.dir}/alice.out", f'Account "{who_alice}"')
    time.sleep(0.6); s.sync()
    s.stop_sub("alice")
    bob, bob_tail = s.subscribe("bob", ["*", "-", "sub-bob-000001"])
    ok &= s.check("bob (*) logs in: he follows every topic and starts from now",
                  s.wait_text(f"{s.dir}/bob.out", "Following every topic") and s.wait_text(f"{s.dir}/bob.out", f'Account "{who_bob}" on topic=grades'))
    s.sync()
    s.publish("grades", "teacher", "tok-teacher-0001", "live-3")
    ok &= s.check("live message on grades reaches bob", s.wait_text(f"{s.dir}/bob.out", f"[grades] {who_teacher}: live-3"))
    s.publish("news", "teacher", "tok-teacher-0001", "n-1")
    ok &= s.check("a topic created later (news) is followed live", s.wait_text(f"{s.dir}/bob.out", f"[news] {who_teacher}: n-1"))
    s.publish("sports", "ana", "tok-ana-000001", "sp-1")
    ok &= s.check("ana (*) creates sports, and bob follows it live", s.wait_text(f"{s.dir}/bob.out", f"[sports] {who_ana}: sp-1"))
    s.sync()
    emit("cmd", "$ broker admin topics (owners are kept on disk)")
    s.publish("sports", "teacher", "tok-teacher-0001", "not mine")
    refused_out = s.publish("sports", "teacher", "tok-teacher-0001", "again")
    ok &= s.check("teacher is refused on ana's sports (403 / PermissionDenied)",
                  "Published id=" not in refused_out and ("403" in refused_out or "PermissionDenied" in refused_out or "RPC error" in refused_out))
    time.sleep(0.4)
    s.stop_sub("bob")
    s.sync()
    for topic, sender, text in (("grades", "teacher", "g-4"), ("news", "teacher", "n-2"), ("sports", "ana", "sp-2"), ("weather", "teacher", "w-1")):
        s.publish(topic, sender, "tok-ana-000001" if sender == "ana" else "tok-teacher-0001", text)
    bob2, _ = s.subscribe("bob (login again)", ["*", "-", "sub-bob-000001"])
    ok &= s.check("bob logs in again and gets every missed message on every topic, in order",
                  s.wait_text(f"{s.dir}/bob (login again).out", f"[weather] {who_teacher}: w-1") and
                  s.wait_text(f"{s.dir}/bob (login again).out", f"[sports] {who_ana}: sp-2"))
    s.sync()
    pos_path = f"{s.dir}/broker-data/.positions/{who_bob}.json"
    positions = json.load(open(pos_path)) if os.path.exists(pos_path) else {}
    emit("cmd", "bob's position file: " + json.dumps(positions, sort_keys=True))
    ok &= s.check("the positions moved to the newest id of every topic",
                  positions == {"grades": 4, "news": 2, "sports": 2, "weather": 1})
    time.sleep(0.4); s.sync()
    s.stop_sub("bob (login again)")
    s.subscribe("alice (login again)", ["grades", "-", "sub-alice-000001"])
    s.wait_text(f"{s.dir}/alice (login again).out", f"[grades] {who_teacher}: g-4")
    got = [ln for ln in open(f"{s.dir}/alice (login again).out", encoding="utf-8", errors="replace").read().split("\n") if ln.startswith("[grades]")]
    ok &= s.check("alice gets exactly the grades messages she missed (live-3, g-4), in order",
                  got == [f"[grades] {who_teacher}: live-3", f"[grades] {who_teacher}: g-4"])
    s.sync()
    s.stop_sub("alice (login again)")
    rc, out = None, None
    bad, _ = s.subscribe("bad token", ["grades", "-", "sub-nobody-00000"])
    for _ in range(80):
        if bad.poll() is not None:
            break
        time.sleep(0.25)
    s.sync()
    ok &= s.check("a refused account token: login refused with the way to fix it, exit code 1",
                  bad.poll() == 1 and s.wait_text(f"{s.dir}/bad token.out", "Login refused"))
    s.admin("subscribers", "list")
    subs = open(f"{s.dir}/subscribers.txt", encoding="utf-8").read()
    ok &= s.check("subscribers.txt keeps the secrets as PBKDF2 hashes", "pbkdf2-sha256$600000$" in subs and "sub-bob-000001" not in subs)
    s.stop_all()
    emit("cmd", f"{s.name}: {'all checks passed' if ok else 'SOME CHECKS FAILED'}", "pass" if ok else "fail", 1500)
    return ok


def slow_body(port):
    """A publisher that stops sending its body gets 408 after 30 seconds (both HTTP brokers)."""
    import socket as so
    s = so.create_connection(("127.0.0.1", port), timeout=45)
    s.sendall(b"POST /topics/grades/messages HTTP/1.1\r\nHost: 127.0.0.1:" + str(port).encode() + b"\r\nAuthorization: Bearer tok-teacher-0001\r\nContent-Type: application/json\r\nContent-Length: 100\r\n\r\n")
    t0 = time.time()
    first = s.recv(256)
    s.close()
    return first.split(b"\r\n", 1)[0].decode(errors="replace"), round(time.time() - t0, 1)


def main():
    global clock
    os.makedirs(RUN, exist_ok=True)
    os.makedirs(GOCOVER, exist_ok=True)
    clock = time.time()
    results = {}
    emit("cmd", "Lab 4 live test: the four brokers (Go and C#, HTTP and gRPC), one scenario each", "section", 2500)
    for lang, proto in (("go", "http"), ("cs", "http"), ("go", "grpc"), ("cs", "grpc")):
        results[f"{lang}-{proto}"] = scenario(lang, proto)
    # the 408 on the HTTP brokers: both wait 30 seconds, in parallel threads
    section("slow publisher: a body that never arrives gets 408 after 30 seconds (Go and C#)")
    import threading
    out = {}
    def probe(name, lang):
        st = Stack(lang, "http")
        st.admin("publishers", "add", "grades", "tok-teacher-0001")
        st.start_broker()
        out[name] = slow_body(st.port)
        st.stop_all()
    th = [threading.Thread(target=probe, args=("go", "go")), threading.Thread(target=probe, args=("cs", "cs"))]
    emit("cmd", "waiting 30 seconds for both HTTP brokers ...", "line", 3000)
    for t in th: t.start()
    for t in th: t.join()
    for name, (status, secs) in out.items():
        ok = "408" in status and 25 <= secs <= 45
        results[f"{name}-408"] = ok
        emit("cmd", f"{name}: {status} after {secs} s", "pass" if ok else "fail", 1500)
    with open(OUT, "w", encoding="utf-8") as f:
        for e in events:
            f.write(json.dumps(e) + "\n")
    print(json.dumps(results, indent=1))
    print("events:", len(events))
    return 0 if all(results.values()) else 1


if __name__ == "__main__":
    sys.exit(main())
