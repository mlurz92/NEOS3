"""Three independent processes, disposable storage, loopback only."""
from contextlib import closing
import hashlib
import json
import pathlib
import queue
import socket
import sqlite3
import subprocess
import sys
import tempfile
import threading
import time

def wait_for(fn, timeout=35):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        result = fn()
        if result:
            return result
        time.sleep(.15)
    raise AssertionError("Expected condition was not reached")

def exercise(binary, assembly):
    with tempfile.TemporaryDirectory(prefix="neos3-raft-proof-") as tmp:
        dirs = [pathlib.Path(tmp) / str(i) for i in range(3)]
        sockets = [socket.socket() for _ in dirs]
        try:
            for sock in sockets:
                sock.bind(("127.0.0.1", 0))
            ports = [str(sock.getsockname()[1]) for sock in sockets]
        finally:
            for sock in sockets:
                sock.close()
        nodes = {}
        def start(i):
            p = subprocess.Popen([binary, assembly, str(dirs[i]), ports[i], *ports],
                                 stdin=subprocess.PIPE, stdout=subprocess.PIPE,
                                 stderr=subprocess.STDOUT, text=True, bufsize=1)
            replies = queue.Queue()
            def read():
                for line in p.stdout:
                    if line.startswith("PROOF "):
                        replies.put(json.loads(line.removeprefix("PROOF ")))
                    else:
                        print("NODE", i, line.rstrip(), file=sys.stderr)
                replies.put(None)
            threading.Thread(target=read, daemon=True).start()
            nodes[i] = p, replies
        def ask(i, text):
            p, replies = nodes[i]
            p.stdin.write(text + "\n")
            p.stdin.flush()
            answer = replies.get(timeout=14)
            assert answer is not None, f"node {i} exited: {p.poll()}"
            return answer
        def kill(i):
            p, _ = nodes.pop(i)
            p.kill()
            p.wait(timeout=8)
        def election():
            # Node 0 is a valid result, so wrap it in a tuple.
            leaders = [i for i in nodes if ask(i, "status")["local"]]
            return tuple(leaders) if len(leaders) == 1 and ask(leaders[0], "ready")["ok"] else None
        def submit(i, text):
            preferred = i
            def attempt():
                nonlocal preferred
                leaders = election()
                if not leaders:
                    return None
                preferred = leaders[0]
                result = ask(preferred, "write " + text)
                if result["ok"]:
                    return result
                # Synthetic titles are immutable operation identifiers. Reuse
                # exactly the same title after a confirmed leadership check.
                if result["reason"] in {"PendingTaskInterruptedException", "NotLeaderException",
                                        "OperationCanceledException", "not-safe-to-write"}:
                    return None
                raise AssertionError(result)
            return wait_for(attempt)
        def converges(sha):
            return all(ask(i, "status")["sha"] == sha for i in nodes)
        def inspect(i, sha, titles):
            path = dirs[i] / "replica.sqlite"
            assert hashlib.sha256(path.read_bytes()).hexdigest().upper() == sha
            with closing(sqlite3.connect(path.as_uri() + "?mode=ro&immutable=1", uri=True)) as db:
                assert db.execute("PRAGMA integrity_check").fetchone() == ("ok",)
                assert [v[0] for v in db.execute("SELECT title FROM tasks ORDER BY id")] == titles
        try:
            for i in range(3):
                start(i)
            (lead,) = wait_for(election)
            first = submit(lead, "DEMO-erster-Stand")
            assert first["ok"], first
            wait_for(lambda: converges(first["sha"]))
            assert submit(lead, "DEMO-erster-Stand")["sha"] == first["sha"]
            for i in nodes:
                inspect(i, first["sha"], ["DEMO-erster-Stand"])
            (lead,) = wait_for(election)
            print("OK Drei eigenständige Peers besitzen dieselbe vollständige und geprüfte SQLite-Kopie", flush=True)

            kill(lead)
            (next_lead,) = wait_for(election)
            assert next_lead != lead
            second = submit(next_lead, "DEMO-nach-Failover")
            assert second["ok"], second
            wait_for(lambda: converges(second["sha"]))
            start(lead)
            wait_for(lambda: converges(second["sha"]))
            for i in nodes:
                inspect(i, second["sha"], ["DEMO-erster-Stand", "DEMO-nach-Failover"])
            print("OK Führender Peer hart beendet; bestätigter Stand erhalten; Rückkehr holt Änderungen nach", flush=True)

            (isolated,) = wait_for(election)
            stopped = [i for i in nodes if i != isolated]
            for i in stopped:
                kill(i)
            denied = ask(isolated, "write DEMO-ohne-Mehrheit")
            assert not denied["ok"], denied
            kill(isolated)
            for i in stopped:
                start(i)
            wait_for(election)
            wait_for(lambda: converges(second["sha"]))
            start(isolated)
            wait_for(lambda: converges(second["sha"]))
            for i in nodes:
                inspect(i, second["sha"], ["DEMO-erster-Stand", "DEMO-nach-Failover"])
            print("OK Einzelner Peer bestätigt nichts; Kaltstart mit Mehrheit erhält den letzten bestätigten Stand", flush=True)

            (active,) = wait_for(election)
            joining = next(i for i in nodes if i != active)
            kill(joining)
            # Replace only the test-owned disposable storage of the failed member.
            dirs[joining] = pathlib.Path(tmp) / "replacement"
            titles = ["DEMO-erster-Stand", "DEMO-nach-Failover"]
            latest = second
            for n in range(10):
                titles.append(f"DEMO-Nachlauf-{n}")
                latest = submit(active, titles[-1])
                assert latest["ok"], latest
            start(joining)
            wait_for(lambda: converges(latest["sha"]), timeout=25)
            for i in nodes:
                inspect(i, latest["sha"], titles)
            print("OK Leerer Ersatzpeer holt den vollständigen Stand nach fortgesetzten Commits nach", flush=True)
            for i in list(nodes):
                kill(i)
            for i in range(3):
                start(i)
            wait_for(election)
            wait_for(lambda: converges(latest["sha"]))
            for i in nodes:
                inspect(i, latest["sha"], titles)
            print("OK Kaltstart aller Peers nach Replikation: exakte Inhalte und SQLite-Integrität", flush=True)
        finally:
            for i in list(nodes):
                kill(i)

if __name__ == "__main__":
    exercise(sys.argv[1], str(pathlib.Path(sys.argv[2]).absolute()))
