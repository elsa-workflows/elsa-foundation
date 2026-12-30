"""Exercise single-file environments with an installed tool, an empty user profile and a local feed."""
import argparse
import json
import os
from pathlib import Path
import shutil
import sqlite3
import subprocess
import tempfile
import time
import zipfile

HERE = Path(__file__).resolve().parent
FILE = "FulfilOrder.elsa"


def proof(feed, destination, work):
    home = work / "home"
    home.mkdir()
    env = dict(os.environ, HOME=str(home), DOTNET_CLI_HOME=str(home), DOTNET_NOLOGO="1",
               DOTNET_CLI_TELEMETRY_OPTOUT="1", NUGET_PACKAGES=str(work / "cache"))
    env.pop("ELSASCRIPT_SOURCE", None)
    config = work / "NuGet.Config"
    config.write_text("<configuration><packageSources><clear /></packageSources></configuration>")
    subprocess.run(["dotnet", "tool", "install", "ElsaScript.Cli", "--version", "0.13.0-innovation",
                    "--tool-path", work / "tools", "--configfile", config, "--add-source", feed],
                   env=env, cwd=work, check=True, timeout=160)
    cli = work / "tools" / ("elsascript.exe" if os.name == "nt" else "elsascript")
    for package in ["Manufacturer.Activities", "Example.Shipping", "Example.Shipping.Features"]:
        with zipfile.ZipFile(next(feed.glob(package + ".[0-9]*.nupkg"))) as z:
            nuspec = z.read(next(n for n in z.namelist() if n.endswith(".nuspec")))
            assert b'ElsaScript' not in nuspec, package

    def save(name, value):
        (destination / (name + ".json")).write_text(json.dumps(value, indent=2) + "\n")
        return value

    def run(folder, *args, fail=None, extra=None):
        p = subprocess.run([cli, *args, "--json"], env={**env, **(extra or {})}, cwd=folder, text=True,
                           input="", capture_output=True, timeout=160)
        assert p.returncode == (2 if fail else 0), (args, p.returncode, p.stdout, p.stderr)
        packet = json.loads(p.stdout)
        if fail:
            assert fail.lower() in packet["error"].lower(), (args, packet)
            print("Refused", fail, flush=True)
        return packet

    original = (HERE / FILE).read_text()

    def single(name, content=original):
        folder = work / name
        folder.mkdir()
        (folder / FILE).write_text(content)
        assert list(folder.iterdir()) == [folder / FILE]
        return folder

    authorize = single("one reviewed file")
    declarations = save("requirements", run(authorize, "requirements", FILE))
    assert not declarations["automatic"] and declarations["features"]["Plant.Inventory"]["motors"] == 8
    assert len(list(authorize.iterdir())) == 1
    run(authorize, FILE, "--source", feed, fail="--trust")
    run(authorize, "restore", FILE, "--source", feed, "--remember", fail="--trust")
    restored = save("restore", run(authorize, "restore", FILE, "--source", feed, "--trust", "--remember", "--lock"))
    assert restored["automatic"] and restored["published"] == ["plant.sourcing"]
    lock = (authorize / (FILE + ".lock.json")).read_bytes()
    (destination / "portable.lock.json").write_bytes(lock)
    assert run(authorize, "requirements", FILE)["automatic"]
    run(single("new feature setting", original.replace("motors: 8", "motors: 9")), FILE, "--source", feed, fail="--trust")
    run(single("new package", original.replace("1.1.0-innovation", "1.1.1-innovation")), FILE, "--source", feed, fail="--trust")
    run(single("different feed"), FILE, "--source", work, fail="Source differs")
    changed = single("changed lock")
    (changed / (FILE + ".lock.json")).write_bytes(lock + b" ")
    run(changed, FILE, fail="Lock differs")
    run(single("injected policy", '@trust("yes")\n' + original), "check", FILE, fail="Unknown annotation")
    print("PASS  no load on inspection, explicit consent, exact graph, settings, source and lock boundaries", flush=True)

    # No manifest, portable lock, source argument, environment override, C# project or custom driver.
    plant = single("clean automatic install")
    held = save("held", run(plant, FILE, "--input", '{"order":"po-1201","units":6}'))
    assert held["tasks"][0]["reference"] == "po-1201"
    state = plant / ".elsa/files" / FILE
    assert (state / "lock.json").read_bytes() == lock
    assert not list(plant.glob("*.json")) and not list(plant.rglob("*.cs*"))
    exports = save("catalog", run(plant, "catalog"))
    assert set(exports["features"]) == {"Plant.Inventory", "Plant.Purchasing"}
    assert {"stockOnHand", "placeOrder", "retry", "SourcingPolicy"} <= {e["name"] for e in exports["exports"]}
    identity = held["run"]
    assert run(plant, "status", identity[:12])["tasks"] == held["tasks"]
    (plant / FILE).write_text('invalid source after admission')
    save("submitted", run(plant, "approve", identity[:12], "--detach"))
    log = state / "worker.log"
    deadline = time.monotonic() + 150
    while time.monotonic() < deadline and not (log.exists() and '"worker":"idle"' in log.read_text()):
        time.sleep(.4)
    assert log.exists() and '"worker":"idle"' in log.read_text(), log.read_text() if log.exists() else "worker missing"
    save("worker", json.loads(log.read_text().splitlines()[-1]))
    report = save("finished", run(plant, "inspect", identity))
    assert report["status"] == "Finished" and report["output"]["result"] == "PO-1201 confirmed by Foundry West"
    assert report["artifact"] == held["artifact"] and report["source"] == original
    steps = [e["step"] for e in report["history"] if e["step"]["phase"] == "completed"]
    assert sorted(s["path"] for s in steps if s["name"] == "stockOnHand") == [["frames"], ["motors"]]
    assert [s["name"] for s in steps].count("placeOrder") == 2 and [s["name"] for s in steps].count("delay") == 1
    child, = [s["childRun"] for s in steps if s["childRun"]]
    policy = save("policy", run(plant, "inspect", child))
    assert policy["parent"] == identity and policy["definition"] == "plant.sourcing" and policy["version"] == "1.1.0"
    assert [policy["artifact"]] == report["dependencies"]
    with sqlite3.connect(state / "live/supplier.db") as db:
        receipts = db.execute("SELECT order_id,units,supplier,accepted FROM requests ORDER BY rowid").fetchall()
    assert receipts == [("po-1201", 6, "Foundry West", n) for n in (0, 1)]
    save("receipts", receipts)
    print("PASS  one file, automatic locked installation, parallel inventory, restart, original source, approval, C# child and supplier retry", flush=True)

    (plant / FILE).write_text(original)
    assert save("stock", run(plant, FILE, "--input", '{"order":"po-1202","units":9}'))["result"] == "Backordered"
    run(plant, "forget", FILE)
    run(single("revoked"), FILE, "--source", feed, fail="--trust")
    assert run(plant, "status", identity)["status"] == "Finished"
    extraction = work / "extracted"
    run(plant, "init", FILE, "--output", extraction)
    assert (extraction / "elsascript.lock.json").read_bytes() == lock
    assert (extraction / FILE).read_text() == original[original.index("import "):]
    run(plant, "init", FILE, "--output", extraction, fail="new project directory")
    run(extraction, "restore", "--source", feed, "--trust")
    assert run(extraction, "check", FILE)["id"] == "plant.fulfil"
    print("PASS  configured stock differs from default, revocation, project extraction and locked project restore", flush=True)

    shipping = (HERE / "Shipping.elsa").read_text()
    disabled = single("disabled", shipping.replace('@feature("Shipping.Rates")', ''))
    run(disabled, "restore", FILE, "--source", feed, "--trust")
    run(disabled, "check", FILE, fail="No compatible export")
    run(single("unknown", shipping.replace("Shipping.Rates", "Shipping.Other")), "restore", FILE,
        "--source", feed, "--trust", fail="Unknown feature")
    run(single("option", original.replace("motors:", "motorz:")), "restore", FILE,
        "--source", feed, "--trust", fail="Unknown setting")
    shutil.copyfile(HERE / "Shipping.elsa", plant / "Shipping.elsa")
    run(plant, "restore", "Shipping.elsa", "--source", feed, "--trust")
    quote = save("quote", run(plant, "Shipping.elsa"))
    assert quote["result"] == {"cost": 100, "currency": "EUR", "outcome": "Oversize"}
    run(plant, "list", fail="--file")
    assert run(plant, "status", identity, "--file", FILE)["status"] == "Finished"
    print("PASS  native package activation, disabled and unknown feature refusal, unchanged shipping quote and workspace isolation", flush=True)

    dynamic = single("references", original.replace('motors: 8', 'motors: env("MOTOR_COUNT"), frames: secret("FRAME_COUNT")'))
    run(dynamic, "restore", FILE, "--source", feed, "--trust", fail="MOTOR_COUNT")
    supplied = {"MOTOR_COUNT":"12", "ELSASCRIPT_SECRET_FRAME_COUNT":"743288"}
    run(dynamic, "restore", FILE, "--source", feed, "--trust", extra=supplied)
    ref = run(dynamic, FILE, "--input", '{"order":"po-1203","units":9}', extra=supplied)
    assert ref["tasks"][0]["reference"] == "po-1203"
    assert all(b"743288" not in p.read_bytes() for p in dynamic.rglob("*.json"))
    assert run(dynamic, "reject", ref["run"], extra=supplied)["result"] == "Rejected"
    print("PASS  symbolic environment and secret references, missing configuration, runtime values and rejection", flush=True)


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Enable Python assertions.")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--feed", type=Path, default=HERE.parent / "packages")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    args.output.mkdir(parents=True)
    with tempfile.TemporaryDirectory() as work:
        proof(args.feed.resolve(), args.output.resolve(), Path(work))
