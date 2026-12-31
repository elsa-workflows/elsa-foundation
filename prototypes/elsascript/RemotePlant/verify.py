"""Exercise 0.14 over a real HTTP connection. Requires the kit, Python 3.9+ and the .NET 10 SDK."""
import argparse
import concurrent.futures
import contextlib
import http.client
import http.server
import json
import os
from pathlib import Path
import secrets
import shutil
import sqlite3
import subprocess
import tempfile
import threading
import time
from urllib.parse import urlparse

ROOT = Path(__file__).resolve().parent.parent


@contextlib.contextmanager
def server(binary, state, port, env):
    process = subprocess.Popen(["dotnet", binary, state, str(port)], env=env, cwd=binary.parent,
                               stdout=subprocess.PIPE, text=True)
    try:
        line = process.stdout.readline()
        assert line, "Plant exited before listening"
        yield json.loads(line)["url"]
    finally:
        process.terminate()
        try:
            process.wait(timeout=35)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()
            raise
        assert process.returncode == 0, process.returncode


@contextlib.contextmanager
def drop_receipt(url, received):
    # A test-only intermediary forwards the request and reads the successful response.
    # Close without returning any response bytes to the CLI.
    class Drop(http.server.BaseHTTPRequestHandler):
        def log_message(self, *args):
            pass

        def forward(self):
            data = bytearray()
            if self.headers.get("Transfer-Encoding") == "chunked":
                while True:
                    length = int(self.rfile.readline().strip(), 16)
                    data.extend(self.rfile.read(length))
                    self.rfile.readline()
                    if not length:
                        break
            else:
                data.extend(self.rfile.read(int(self.headers.get("Content-Length", "0"))))
            with contextlib.closing(http.client.HTTPConnection(urlparse(url).netloc, timeout=25)) as client:
                client.request(self.command, self.path, bytes(data), {"Authorization": self.headers["Authorization"],
                                                                     "Content-Type": "application/json"})
                result = client.getresponse()
                body = result.read()
                assert result.status == 200, (result.status, body)
                if self.command == "POST":
                    received.append(json.loads(body))
                    self.close_connection = True
                    return
                self.send_response(200)
                self.send_header("Content-Type", "application/json")
                self.end_headers()
                self.wfile.write(body)

        do_GET = do_POST = forward

    with http.server.HTTPServer(("127.0.0.1", 0), Drop) as proxy:
        thread = threading.Thread(target=proxy.serve_forever, daemon=True)
        thread.start()
        try:
            yield "http://127.0.0.1:" + str(proxy.server_port)
        finally:
            proxy.shutdown()
            thread.join()


def proof(binary, feed, out, work):
    operator, manager = secrets.token_hex(32), secrets.token_hex(32)
    state = work / "state"
    clean = dict(os.environ, DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1",
                 DOTNET_USE_POLLING_FILE_WATCHER="1", NO_PROXY="127.0.0.1", no_proxy="127.0.0.1")
    for key in ["ELSASCRIPT_SOURCE", "PLANT_OPERATOR_TOKEN", "PLANT_MANAGER_TOKEN", "ELSASCRIPT_TOKEN"]:
        clean.pop(key, None)
    plant_env = dict(clean, PLANT_OPERATOR_TOKEN=operator, PLANT_MANAGER_TOKEN=manager, PLANT_OWNERSHIP="application", PLANT_DRAFTS="0")
    source = (ROOT / "Standalone/FulfilOrder.elsa").read_text()
    tool_feed = work / "tool-feed"
    tool_feed.mkdir()
    shutil.copy(feed / "ElsaScript.Cli.0.14.0-innovation.nupkg", tool_feed)
    config = work / "offline.config"
    config.write_text("<configuration><packageSources><clear /></packageSources></configuration>")

    def save(name, value):
        (out / (name + ".json")).write_text(json.dumps(value, indent=2) + "\n")
        return value

    def install(user, credential):
        home = work / user
        folder = home / "work"
        folder.mkdir(parents=True)
        env = dict(clean, DOTNET_CLI_HOME=str(home), HOME=str(home), NUGET_PACKAGES=str(home / "cache"))
        subprocess.run(["dotnet", "tool", "install", "ElsaScript.Cli", "--version", "0.14.0-innovation",
                        "--tool-path", home / "bin", "--configfile", config, "--add-source", tool_feed],
                       cwd=home, env=env, check=True, timeout=150)
        executable = home / "bin" / ("elsascript.exe" if os.name == "nt" else "elsascript")
        assert not list(home.rglob("Manufacturer*.dll"))

        def invoke(*args, fail=None, token=credential, human=False):
            options = [] if args[0] == "connect" else ["--target", "plant"]
            p = subprocess.run([executable, *args, *options, *([] if human else ["--json"])], cwd=folder, input="",
                               env=dict(env, ELSASCRIPT_TOKEN=token), text=True, capture_output=True, timeout=85)
            assert all(value not in p.stdout + p.stderr for value in (operator, manager))
            assert p.returncode == (2 if fail else 0), (args, p.returncode, p.stdout, p.stderr)
            if human:
                return p.stdout
            data = json.loads(p.stdout)
            if fail:
                assert fail.lower() in data["error"].lower(), (args, data)
                print("Refused", fail, flush=True)
            return data
        return invoke, folder

    op, desk = install("operator", operator)
    decide, inbox = install("manager", manager)
    file = desk / "FulfilOrder.elsa"
    file.write_text(source)
    order = ("run", "plant.fulfil", "--input", '{"order":"po-1301","units":6}', "--key", "plant-po-1301")
    connect = ("--name", "plant")
    with server(binary, state, 0, plant_env) as url:
        port = urlparse(url).port
        op("connect", "http://plant.example", *connect, fail="HTTPS")
        op("connect", url, *connect, token=secrets.token_hex(32), fail="Authentication failed")
        op("connect", url, *connect, token="", fail="ELSASCRIPT_TOKEN")
        assert op("connect", url, *connect)["subject"] == "operator"
        op("connect", url, *connect, fail="already exists")
        assert decide("connect", url, *connect)["subject"] == "manager"
        catalog = save("catalog", op("catalog"))
        assert {e["name"] for e in catalog["exports"]} == {"placeOrder", "stockOnHand", "requestApproval", "upperCase", "retry"}
        assert {w["id"]: w["canStart"] for w in catalog["workflows"]} == {"plant.fulfil": True, "plant.sourcing": False}
        assert "Plant.stockOnHand" in op("catalog", human=True)
        checked = save("checked", op("check", file.name))
        assert checked["valid"] and checked["id"] == "plant.fulfil"
        file.write_text(source.replace("motors: 8", "motors: 99"))
        assert op("check", file.name, fail="feature settings")["line"] == 5
        file.write_text(source.replace("1.1.0-innovation", "9.0.0"))
        assert op("check", file.name, fail="does not provide")["line"] == 1
        file.write_text(source.replace("stockOnHand", "missingOperation"))
        op("check", file.name, fail="missingOperation")
        file.write_text(source.replace("attempts: 2", "attempts: 0"))
        op("check", file.name, fail="1 to 100")
        file.write_text(source.replace("plant.fulfil", "plant.draft"))
        assert op("check", file.name)["id"] == "plant.draft"
        assert op("catalog") == catalog
        op("run", file.name, fail="published definition")
        op("run", "plant.sourcing", fail="Not authorized")
        op("run", "plant.fulfil", "--input", "{}", fail="Arguments")
        decide(*order, fail="Not authorized")
        assert not (desk / ".elsa").exists()
        with sqlite3.connect(state / "actor.db") as db:
            assert db.execute("SELECT COUNT(*) FROM FoundationRootBirths").fetchone() == (0,)
        print("PASS  two clean installations, authenticated discovery, native and extension checks without publishing, restoring or starting", flush=True)

        lost = []
        with drop_receipt(url, lost) as proxy:
            op("connect", proxy, *connect, "--replace")
            op(*order, fail="--key plant-po-1301")
        original, = lost
        save("lost", original)
        assert not original["replayed"]
        run = original["run"]
        op("connect", url, *connect, "--replace")
        held = save("held", op("wait", run))
        assert held["tasks"][0]["reference"] == "po-1301"
        task = held["tasks"][0]["id"]
        op("approve", run, "--task", task, fail="Not authorized")
        op("cancel", run, fail="Not authorized")
        assert op("status", run[:12])["tasks"] == held["tasks"]
        file.unlink()
        print("PASS  response dropped after admission, order held, operator denied approval and cancellation", flush=True)

    with server(binary, state, port, plant_env) as url:
        with concurrent.futures.ThreadPoolExecutor(2) as pool:
            replays = list(pool.map(lambda _: op(*order), range(2)))
        assert all(r == dict(original, replayed=True) for r in replays)
        save("replayed", replays)
        op("run", "plant.fulfil", "--key", order[-1], "--input", '{"order":"po-1301","units":7}', fail="different")
        with sqlite3.connect(state / "actor.db") as db:
            assert db.execute("SELECT Reference FROM FoundationRootBirths").fetchall() == [(run,)]
        assert decide("status", run)["tasks"] == held["tasks"]
        decide("approve", run, "--task", "wrong", fail="not open")
        assert decide("approve", run[:12])["answered"] == task
        decide("reject", run, "--task", task, fail="not open")
        # No client polls while the service handles the timer and both supplier attempts.
        deadline = time.monotonic() + 60
        while time.monotonic() < deadline:
            if (state / "supplier.db").exists():
                with sqlite3.connect(state / "supplier.db") as db:
                    if db.execute("SELECT COUNT(*) FROM sqlite_master WHERE name='requests'").fetchone()[0] and \
                       db.execute("SELECT COUNT(*) FROM requests").fetchone()[0] == 2:
                        break
            time.sleep(.25)
        else:
            raise AssertionError("Server did not advance independently")
        assert op("wait", run)["result"] == "PO-1301 confirmed by Foundry West"
        report = save("finished", op("inspect", run))
        assert report["source"] == source and report["artifact"] == original["artifact"]
        steps = [e["step"] for e in report["history"] if e["step"]["phase"] == "completed"]
        assert sorted(s["path"] for s in steps if s["name"] == "stockOnHand") == [["frames"], ["motors"]]
        assert [s["name"] for s in steps].count("placeOrder") == 2 and [s["name"] for s in steps].count("delay") == 1
        child, = [s["childRun"] for s in steps if s["childRun"]]
        policy = save("policy", decide("inspect", child))
        assert policy["parent"] == run and policy["definition"] == "plant.sourcing" and policy["version"] == "1.1.0"
        assert report["dependencies"] == checked["dependencies"] == [policy["artifact"]]
        assert op("logs", run)["history"] == report["history"]
        with sqlite3.connect(state / "supplier.db") as db:
            receipts = db.execute("SELECT run,order_id,units,supplier,accepted FROM requests ORDER BY rowid").fetchall()
        assert receipts == [(run, "po-1301", 6, "Foundry West", n) for n in (0, 1)]
        save("receipts", receipts)
        print("PASS  restart, concurrent replays, one admitted order, separate manager, autonomous retry and pinned C# child", flush=True)

        def start(reference, count=6):
            return op("run", "plant.fulfil", "--input", json.dumps(dict(order=reference, units=count)))["run"]
        rejected = start("po-1302")
        assert op("wait", rejected)["tasks"]
        decide("reject", rejected)
        assert op("wait", rejected)["result"] == "Rejected"
        cancelled = start("po-1303")
        assert op("wait", cancelled)["tasks"]
        decide("cancel", cancelled)
        assert save("cancelled", op("inspect", cancelled))["status"] == "Cancelled"
        assert op("wait", start("po-1304", 9))["result"] == "Backordered"
        assert op(*order)["run"] == run
        print("PASS  rejection, cancellation, configured inventory and completed replay", flush=True)

    for folder in (desk, inbox):
        assert not list(folder.iterdir())
        profile = (folder.parent / ".elsascript/connections/plant.json").read_text()
        assert operator not in profile and manager not in profile
    # Recreate the narrow crash window after native admission but before the journal records its ID.
    with sqlite3.connect(state / "starts.db") as db:
        db.execute("UPDATE starts SET run = NULL WHERE run = ?", (run,))
    with server(binary, state, port, plant_env):
        assert op(*order) == dict(original, replayed=True)
        with sqlite3.connect(state / "actor.db") as db:
            assert db.execute("SELECT COUNT(*) FROM FoundationRootBirths").fetchone() == (5,)
    print("PASS  native duplicate receipt repairs an interrupted journal, no client workspace or stored tokens", flush=True)

    # Only the application owner deploys. Replace a private server copy while keeping the same store.
    replacement = work / "replacement"
    shutil.copytree(binary.parent, replacement)
    (replacement / "Workflows/FulfilOrder.elsa").write_text(source.replace('"Backordered"', '"Supply pending"'))
    with server(replacement / binary.name, state, port, plant_env):
        active = next(w for w in op("catalog")["workflows"] if w["id"] == "plant.fulfil")
        assert active["artifactId"] != original["artifact"]
        assert op(*order) == dict(original, replayed=True)
        changed = save("replacement", op("wait", start("po-1305", 9)))
        assert changed["artifact"] == active["artifactId"] and changed["result"] == "Supply pending"
        assert op("inspect", run)["source"] == source
    print("PASS  replay after a new publication keeps the original run and new requests use the replacement", flush=True)


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Enable assertions.")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--feed", type=Path, default=ROOT / "packages")
    parser.add_argument("--server", type=Path, default=ROOT / "server/RemotePlant.dll")
    parser.add_argument("--output", type=Path, required=True)
    arguments = parser.parse_args()
    arguments.output.mkdir(parents=True)
    with tempfile.TemporaryDirectory() as work:
        proof(arguments.server.resolve(), arguments.feed.resolve(), arguments.output.resolve(), Path(work))
