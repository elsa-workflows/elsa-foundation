"""Exercise an installed .NET tool in disposable workspaces, without the .NET application or a custom driver."""
import argparse
import json
import os
from pathlib import Path
import shutil
import sqlite3
import subprocess
import tempfile
import time

ROOT = Path(__file__).resolve().parent


def proof(feed, destination, work):
    env = dict(os.environ, HOME=str(work), DOTNET_CLI_HOME=str(work), DOTNET_NOLOGO="1",
               DOTNET_CLI_TELEMETRY_OPTOUT="1", NUGET_PACKAGES=str(work / "cache"))
    config = work / "NuGet.Config"
    config.write_text("<configuration><packageSources><clear /></packageSources></configuration>")
    subprocess.run(["dotnet", "tool", "install", "ElsaScript.Cli", "--version", "0.12.0-innovation",
                    "--tool-path", work / "tools", "--configfile", config, "--add-source", feed],
                   env=env, cwd=work, check=True, timeout=160)
    cli = work / "tools" / ("elsascript.exe" if os.name == "nt" else "elsascript")
    standalone = work / "single files"
    standalone.mkdir()
    for path in ROOT.glob("*.elsa"):
        shutil.copyfile(path, standalone / path.name)
    plant = work / "Plant"
    plant.mkdir()
    for name in ("elsascript.json", "elsascript.lock.json"):
        if (ROOT / "Plant" / name).exists():
            shutil.copyfile(ROOT / "Plant" / name, plant / name)
    scripts = ROOT / "Plant" / "Workflows"
    if not (scripts / "FulfilOrder.elsa").exists():
        scripts = ROOT.parent / "Manufacturer" / "Workflows"
    shutil.copytree(scripts, plant / "Workflows")
    assert not list(plant.rglob("*.cs*"))

    def invoke(*args, folder=standalone, fail=None, stdin=None, plain=False):
        result = subprocess.run([cli, *args, *([] if plain else ["--json"])], cwd=folder, env=env, text=True,
                                capture_output=True, timeout=150, input=stdin)
        assert result.returncode == (2 if fail else 0), (args, result.stderr, result.stdout)
        if plain:
            return result.stdout.strip()
        packet = json.loads(result.stdout)
        if fail:
            assert fail.lower() in packet["error"].lower(), (args, packet)
            print("Refused", fail, flush=True)
        return packet

    def save(name, value):
        (destination / (name + ".json")).write_text(json.dumps(value, indent=2) + "\n")
        return value

    def order(*args, **kwargs):
        return invoke(*args, "--project", plant, **kwargs)

    def await_worker(folder):
        # No foreground CLI operation is allowed to drive the timer before this worker exits.
        log = folder / ".elsa" / "worker.log"
        deadline = time.monotonic() + 120
        while time.monotonic() < deadline:
            if log.exists() and '"worker":"idle"' in log.read_text():
                return json.loads(log.read_text().splitlines()[-1])
            time.sleep(.3)
        raise TimeoutError(log.read_text() if log.exists() else "worker did not start")

    assert invoke("--version")["version"] == "0.12.0-innovation"
    assert invoke("hello.elsa", "--input", '{"name":"Sipke"}', plain=True) == "Hello, Sipke"
    inputs = standalone / "inputs.json"
    inputs.write_text('{"name":"CLI"}')
    hello = save("hello", invoke("run", "hello.elsa", "--input", "@inputs.json"))
    assert hello["result"] == "Hello, CLI" and hello["status"] == "Finished"
    assert invoke("check", "hello.elsa")["artifactId"] == hello["artifact"]
    invoke("hello.elsa", "--input", '{"name":4}', fail="Arguments do not match")
    (standalone / "choices.elsa").write_text('workflow A() { return 1 }\nworkflow B() { return 2 }')
    invoke("choices.elsa", fail="Choose an entry")
    assert invoke("choices.elsa", "--entry", "B")["result"] == 2
    assert invoke("approval.elsa", "--interactive", stdin="approve\n", plain=True) == "Approved"
    print("PASS  direct and explicit file execution, JSON and human output, entry selection, interactive approval", flush=True)

    timer = save("detached", invoke("timer.elsa", "--input", '{"message":"still working"}', "--detach"))
    assert timer["status"] == "Running"
    save("worker", await_worker(standalone))
    resumed = save("resumed", invoke("status", timer["run"][:12]))
    assert resumed["result"] == "STILL WORKING" and resumed["run"] == timer["run"]
    assert invoke("worker")["worker"] == "idle"
    print("PASS  detached timer completed in an independent worker before the next CLI command", flush=True)

    pending = invoke("approval.elsa")
    invoke("approve", pending["run"], "--task", "wrong", fail="not open")
    cancelled = save("cancelled", invoke("cancel", pending["run"][:12]))
    assert cancelled["status"] == "Cancelled"
    invoke("approve", pending["run"], fail="No open approval")
    assert invoke("reject", invoke("approval.elsa")["run"])["result"] == "Held"
    print("PASS  cancellation, wrong and late decisions, rejection", flush=True)

    source = plant / "Workflows/FulfilOrder.elsa"
    original = source.read_text()
    invoke("check", source, fail="No compatible export")
    order("check", "FulfilOrder.elsa", fail="restore")
    order("restore", "--source", feed, fail="--trust")
    restored = save("restore", order("restore", "--source", feed, "--trust"))
    assert restored["published"] == ["plant.sourcing"]
    lock = plant / "elsascript.lock.json"
    saved = lock.read_bytes()
    shutil.copyfile(lock, destination / lock.name)
    package = plant / ".elsa/libraries/Manufacturer.Activities.dll"
    package.write_bytes(b"invalid")
    order("catalog", fail="Missing or changed")
    order("restore", "--source", feed, "--trust")
    assert saved == lock.read_bytes()
    lock.write_bytes(saved + b" ")
    order("catalog", fail="lock changed")
    lock.write_bytes(saved)
    if os.name != "nt":
        alias = work / "linked project"
        alias.symlink_to(plant, target_is_directory=True)
        assert invoke("catalog", folder=plant) == invoke("catalog", "--project", alias)
    catalog = save("catalog", order("catalog"))
    assert {"stockOnHand", "placeOrder", "retry", "upperCase", "SourcingPolicy"} <= {x["name"] for x in catalog["exports"]}
    print("PASS  trust opt-in, locked offline restore, assembly and lock integrity, public module and extension", flush=True)

    preview = order("check", "FulfilOrder.elsa")
    held = save("approval", order("run", "FulfilOrder.elsa", "--input", '{"order":"po-1042","units":6}'))
    run = held["run"]
    assert held["tasks"][0]["reference"] == "po-1042" and held["artifact"] == preview["artifactId"]
    assert order("list")["runs"][0]["run"] == run
    assert order("wait", run)["tasks"] == held["tasks"]
    source.write_text("invalid edited source")
    save("submitted", order("approve", run[:12], "--detach"))
    save("supplier-worker", await_worker(plant))
    finished = save("finished", order("inspect", run))
    assert finished["status"] == "Finished" and finished["output"]["result"] == "PO-1042 confirmed by Foundry West"
    assert finished["artifact"] == held["artifact"] and finished["source"] == original
    steps = [h["step"] for h in save("logs", order("logs", run))["history"]]
    done = [s for s in steps if s["phase"] == "completed"]
    assert sorted(s["path"] for s in done if s["name"] == "stockOnHand") == [["frames"], ["motors"]]
    assert [s["name"] for s in done].count("placeOrder") == 2
    assert [s["name"] for s in done].count("delay") == 1
    child, = [s["childRun"] for s in done if s["childRun"]]
    policy = save("policy", order("inspect", child))
    assert policy["parent"] == run and policy["definition"] == "plant.sourcing" and policy["version"] == "1.1.0"
    assert finished["dependencies"] == [policy["artifact"]]
    with sqlite3.connect(plant / ".elsa/live/supplier.db") as db:
        receipts = db.execute("SELECT order_id,units,supplier,accepted FROM requests ORDER BY rowid").fetchall()
    assert receipts == [("po-1042", 6, "Foundry West", n) for n in (0, 1)]
    save("supplier", receipts)
    print("PASS  unchanged manufacturer script, parallel inventory, original publication after edit, C# child, retry and supplier receipts", flush=True)


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Enable Python assertions.")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--feed", type=Path, default=ROOT.parent / "packages")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    args.output.mkdir(parents=True)
    with tempfile.TemporaryDirectory() as temp:
        proof(args.feed.resolve(), args.output.resolve(), Path(temp))
