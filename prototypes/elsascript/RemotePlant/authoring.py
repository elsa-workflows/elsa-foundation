"""Execute the full authoring lifecycle with the installed CLI and a separate plant service."""
import argparse
import json
import os
from pathlib import Path
import secrets
import shutil
import sqlite3
import subprocess
import tempfile
from urllib.parse import urlparse

from verify import ROOT, server


def proof(binary, feed, out, work):
    tokens = {person: secrets.token_hex(32) for person in ("operator", "author", "publisher", "manager", "finance")}
    env = {k: v for k, v in os.environ.items() if not k.startswith(("PLANT_", "ELSASCRIPT_"))}
    env.update(DOTNET_NOLOGO="1", DOTNET_CLI_TELEMETRY_OPTOUT="1", HOME=str(work),
               DOTNET_CLI_HOME=str(work), NUGET_PACKAGES=str(work / "cache"),
               DOTNET_USE_POLLING_FILE_WATCHER="1", NO_PROXY="127.0.0.1", no_proxy="127.0.0.1")
    plant = dict(env, PLANT_DRAFTS="1", **{"PLANT_" + k.upper() + "_TOKEN": v for k, v in tokens.items()})
    state = work / "live"
    isolated = state / "drafts"
    tool_feed = work / "tool-feed"
    tool_feed.mkdir()
    shutil.copy(feed / "ElsaScript.Cli.0.14.0-innovation.nupkg", tool_feed)
    config = work / "offline.config"
    config.write_text("<configuration><packageSources><clear /></packageSources></configuration>")
    subprocess.run(["dotnet", "tool", "install", "ElsaScript.Cli", "--version", "0.14.0-innovation",
                    "--tool-path", work / "bin", "--configfile", config, "--add-source", tool_feed],
                   cwd=work, env=env, check=True, timeout=160)
    cli = work / "bin" / ("elsascript.exe" if os.name == "nt" else "elsascript")
    assert not list((work / "bin").rglob("Manufacturer*.dll"))
    for name in tokens:
        (work / name).mkdir()

    def save(name, value):
        (out / (name + ".json")).write_text(json.dumps(value, indent=2) + "\n")
        return value

    def call(person, *args, fail=None, plain=False):
        home = work / person
        args = [*args, *(["--name", "plant"] if args[0] == "connect" else ["--target", "plant"])]
        p = subprocess.run([cli, *args, *([] if plain else ["--json"])], text=True, capture_output=True,
                           cwd=home, input="", timeout=100,
                           env=dict(env, HOME=str(home), DOTNET_CLI_HOME=str(home), ELSASCRIPT_TOKEN=tokens[person]))
        assert not any(token in p.stdout + p.stderr for token in tokens.values())
        assert p.returncode == (2 if fail else 0), (person, args, p.stdout, p.stderr)
        if plain:
            return p.stdout
        data = json.loads(p.stdout)
        if fail:
            assert fail.lower() in data["error"].lower(), (person, args, data)
            print("Refused", person, args[0], fail, flush=True)
        return data

    def receipts(folder):
        file = folder / "supplier.db"
        if not file.exists():
            return []
        with sqlite3.connect(file) as db:
            if not db.execute("SELECT COUNT(*) FROM sqlite_master WHERE name='requests'").fetchone()[0]:
                return []
            return db.execute("SELECT order_id, supplier, accepted FROM requests ORDER BY rowid").fetchall()

    def inputs(order, count=6):
        return json.dumps(dict(order=order, units=count))

    def submit(name, count=6):
        return call("operator", "run", "plant.fulfil", "--key", name, "--input", inputs(name, count))["run"]

    def wait(run, draft=False):
        return call("manager", "wait", run, *(["--draft"] if draft else []))

    def approval(run, who, draft=False):
        task, = wait(run, draft)["tasks"]
        assert task["assigneeId"] == who, task
        assert call(who, "approve", run, "--task", task["id"], *(["--draft"] if draft else []))["answered"] == task["id"]

    file = work / "author" / "Order.elsa"
    original = (ROOT / "Standalone/FulfilOrder.elsa").read_text()
    finance = (ROOT / "RemotePlant/Finance.elsa").read_text()
    with server(binary, state, 0, plant) as url:
        port = urlparse(url).port
        for person in tokens:
            assert call(person, "connect", url)["subject"] == person
        catalog = save("catalog", call("author", "catalog"))
        assert catalog["drafts"] and {w["id"]: w["ownership"] for w in catalog["workflows"]} == {
            "plant.fulfil": "server", "plant.sourcing": "application"}
        old = submit("po-1401")
        held = save("held-v1", wait(old))
        assert held["version"] == "1.0.0" and held["tasks"][0]["assigneeId"] == "manager"
        call("operator", "pull", "plant.fulfil", fail="not authorized")
        call("author", "pull", "plant.fulfil", "--output", file.name)
        assert file.read_text() == original
        call("author", "pull", "plant.fulfil", "--output", file.name, fail="exists")
        file.write_text('@id("plant.sourcing")\nworkflow Replacement() { return "Unauthorized" }')
        call("author", "preview", file.name, fail="application-managed")
        file.write_text(finance.replace("10000", "12000"))
        rival = call("author", "preview", file.name)["proposal"]
        file.write_text(finance)
        preview = save("preview", call("author", "preview", file.name))
        proposal = preview["proposal"]
        assert preview == call("publisher", "proposal", proposal[:12])
        review = preview["review"]
        assert review["source"] == finance and review["originalSource"] == original
        assert review["baseArtifact"] == held["artifact"] and review["version"] == "2.0.0"
        comparison = review["comparison"]
        assert comparison["pins"] == comparison["previousPins"] and len(comparison["pins"]) == 1
        assert not comparison["inputsChanged"] and not comparison["outputChanged"]
        assert any("finance" in line for line in comparison["changes"]["added"])
        displayed = call("publisher", "proposal", proposal, plain=True)
        assert "finance" in displayed and proposal in displayed
        (out / "review.txt").write_text(displayed)
        call("author", "publish", "--proposal", proposal, fail="not authorized")
        call("publisher", "run", "--draft", "--proposal", proposal, fail="not authorized")
        assert call("author", "audit")["releases"] == []
        print("PASS  held v1, protected source, application ownership, review across identities and distinct permissions", flush=True)

        draft = save("draft-start", call("author", "run", "--draft", "--proposal", proposal, "--input", inputs("trial")))
        assert draft["artifact"] == review["artifact"]
        trial = draft["run"]
        assert wait(trial, True)["tasks"][0]["assigneeId"] == "manager"
        call("manager", "inspect", trial, fail="unknown")
        call("operator", "inspect", trial, "--draft", fail="not authorized")
        file.write_text("invalid local changes after preview")
        (work / "publisher" / file.name).write_text(file.read_text())
        call("publisher", "publish", file.name, "--preview", proposal, fail="file changed")
        approval(trial, "manager", True)
        stage = save("draft-finance", wait(trial, True))
        assert stage["tasks"][0]["assigneeId"] == "finance"
        call("manager", "approve", trial, "--draft", fail="not authorized")
        assert not receipts(state) and not receipts(isolated)
        print("PASS  draft paused at finance, wrong assignee and changed file refused, live store untouched", flush=True)

    with server(binary, state, port, plant):
        assert call("publisher", "proposal", proposal) == preview
        approval(trial, "finance", True)
        assert wait(trial, True)["result"] == "TRIAL confirmed by Foundry West"
        draft_result = save("draft-result", call("author", "inspect", trial, "--draft"))
        assert draft_result["source"] == finance and draft_result["artifact"] == review["artifact"]
        assert not receipts(state) and receipts(isolated) == [("trial", "Foundry West", n) for n in (0, 1)]
        save("before-publish", dict(live=receipts(state), draft=receipts(isolated)))
        assert call("publisher", "pull", "plant.fulfil")["source"] == original
        assert wait(old)["tasks"] == held["tasks"]
        file.write_text(finance)
        quick = call("author", "run", file.name, "--draft", "--input", inputs("small-stock", 9))
        assert wait(quick["run"], True)["result"] == "Backordered"
        publish = save("published", call("publisher", "publish", "--proposal", proposal))
        assert publish["release"]["artifact"] == draft_result["artifact"] and not publish["replayed"]
        assert publish["release"]["author"] == "author" and publish["release"]["publisher"] == "publisher"
        call("publisher", "publish", "--proposal", rival, fail="stale")
        call("author", "run", "--draft", "--proposal", rival, fail="stale")
        print("PASS  draft restart and isolated supplier, exact tested artifact published, competing preview refused", flush=True)

    with server(binary, state, port, plant):
        assert call("publisher", "pull", "plant.fulfil")["source"] == finance
        assert call("publisher", "publish", "--proposal", proposal)["replayed"]
        audit = save("audit", call("author", "audit"))
        assert audit["releases"] == [publish["release"]]
        approval(old, "manager")
        assert wait(old)["result"] == "PO-1401 confirmed by Foundry West"
        previous = save("original-result", call("operator", "inspect", old))
        assert previous["artifact"] == held["artifact"] and previous["source"] == original
        fresh = submit("po-1402")
        approval(fresh, "manager")
        finance_task = save("production-finance", wait(fresh))
        assert finance_task["tasks"][0]["assigneeId"] == "finance"
        call("manager", "approve", fresh, fail="not authorized")
        assert all(row[0] == "po-1401" for row in receipts(state))
        approval(fresh, "finance")
        assert wait(fresh)["result"] == "PO-1402 confirmed by Foundry West"
        live = save("new-result", call("operator", "inspect", fresh))
        assert live["artifact"] == draft_result["artifact"] and live["dependencies"] == draft_result["dependencies"]
        boundary = submit("po-1403", 5)
        approval(boundary, "manager")
        assert wait(boundary)["result"] == "PO-1403 confirmed by Foundry West"
        assert receipts(state) == [(order, "Foundry West", n) for order in ["po-1401", "po-1402", "po-1403"] for n in (0, 1)]
        save("supplier", dict(live=receipts(state), draft=receipts(isolated)))
        print("PASS  publication and audit persisted, held run finished v1, v2 requires finance only above EUR 10,000", flush=True)

    # Simulate the narrow gap between activation and confirmation in a disposable copy.
    with sqlite3.connect(state / "proposals.db") as db:
        assert db.execute("UPDATE releases SET confirmed=0 WHERE proposal=?", (proposal,)).rowcount == 1
        assert db.execute("UPDATE proposals SET bundle=? WHERE id=?", (b"damaged", rival)).rowcount == 1
    with server(binary, state, port, dict(plant, PLANT_DRAFTS="0")):
        call("publisher", "publish", "--proposal", rival, fail="digest mismatch")
        assert call("publisher", "audit") == audit
        print("PASS  damaged bundle refused and interrupted audit acknowledgement reconciled", flush=True)
        assert not call("author", "catalog")["drafts"]
        latest = call("author", "preview", file.name)
        call("author", "run", "--draft", "--proposal", latest["proposal"], fail="disabled")
        call("publisher", "publish", "--proposal", latest["proposal"], fail="unchanged")
        assert call("publisher", "audit") == audit
        print("PASS  unavailable draft host fails closed and identical proposal cannot create a new release", flush=True)
        changed = finance.replace("10000", "15000").replace("10,000", "15,000")
        file.write_text(changed)
        (work / "publisher" / file.name).write_text(changed)
        update = call("author", "preview", file.name)
        receipt = call("publisher", "publish", file.name, "--preview", update["proposal"])
        assert receipt["release"]["artifact"] == update["review"]["artifact"]
        assert call("publisher", "pull", "plant.fulfil")["source"] == changed
        assert call("publisher", "publish", "--proposal", proposal)["replayed"]
        assert len(call("publisher", "audit")["releases"]) == 2
        assert call("author", "pull", "plant.fulfil")["source"] == changed
        print("PASS  file-backed promotion and replay of an older receipt preserve the latest active version", flush=True)


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Enable assertions.")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--feed", type=Path, default=ROOT / "packages")
    parser.add_argument("--server", type=Path, default=ROOT / "server/RemotePlant.dll")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    args.output.mkdir(parents=True)
    with tempfile.TemporaryDirectory() as work:
        proof(args.server.resolve(), args.feed.resolve(), args.output.resolve(), Path(work))
