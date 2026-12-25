"""Run the actual local Elsa shell in a different process for every operation."""
import argparse
import datetime
import json
import pathlib
import shutil
import sqlite3
import subprocess
import tempfile

ROOT = pathlib.Path(__file__).resolve().parent
HOST = "ElsaScript.InvoiceHost.dll"
DLL = ROOT / HOST
if not DLL.exists():
    DLL = ROOT / "InvoiceHost/bin/Release/net10.0" / HOST


def invoke(state, operation, *args, failure=None):
    command = ["dotnet", str(DLL), operation, str(state), *map(str, args)]
    completed = subprocess.run(command, capture_output=True, text=True, timeout=110)
    if failure:
        assert completed.returncode != 0 and failure.lower() in completed.stderr.lower(), completed
        print("Refused", failure, flush=True)
        return
    if completed.returncode:
        raise RuntimeError(completed.stderr)
    report = json.loads(completed.stdout.strip().splitlines()[-1])
    print(operation, report["process"], report["run"][:10], report["status"],
          report["output"] or ("Awaiting approval" if report["task"] else "Waiting for retry" if report["waiting"] else ""),
          flush=True)
    return report


def decide(state, report, action):
    return invoke(state, action, report["run"], report["task"]["id"])


def delivery(state, run):
    with sqlite3.connect(state / "gateway.db") as db:
        return db.execute("SELECT invoice,delivered FROM attempts WHERE run=? ORDER BY rowid", (run,)).fetchall()


def proof(state, scripts, evidence):
    evidence.mkdir(parents=True, exist_ok=True)

    def save(name, report):
        (evidence / (name + ".json")).write_text(json.dumps(report, indent=2) + "\n")
        return report

    source = scripts / "invoice.elsa"
    original = source.read_text()
    started = save("approval", invoke(state, "start", scripts))
    assert started["task"]["reference"] == "INV-1042"
    run = started["run"]
    assert started["status"] == "Running" and started["task"]["assigneeId"] == "manager"
    assert started["source"] == original and len(started["imports"]) == 3
    source.write_text(original.replace("Delivered", "Revised result").replace("1.0.0", "1.1.0"))
    other = invoke(state, "start", scripts, "INV-1043")
    assert other["task"]["reference"] == "INV-1043"
    assert other["version"] == "1.1.0" and other["artifact"] != started["artifact"]
    pending = invoke(state, "show", run)
    assert pending["task"] == started["task"] and pending["source"] == original
    retry = save("retry", decide(state, pending, "approve"))
    assert retry["status"] == "Running" and retry["waiting"] and not retry["task"]
    assert delivery(state, run) == [("INV-1042", 0)]
    resumed = invoke(state, "show", run)
    assert resumed["waiting"] and resumed["history"] == retry["history"]
    result = save("completed", invoke(state, "wait", run))
    reports = [started, pending, retry, resumed, result]
    assert len({r["process"] for r in reports}) == len(reports)
    assert all(r["run"] == run and r["artifact"] == started["artifact"] and r["source"] == original for r in reports)
    elapsed = (datetime.datetime.fromisoformat(result["observedAt"][:19]) - datetime.datetime.fromisoformat(retry["observedAt"][:19])).total_seconds()
    assert elapsed >= 14 and result["status"] == "Finished" and result["output"]["result"] == "Delivered"
    assert delivery(state, run) == [("INV-1042", 0), ("INV-1042", 1)]
    events = [e["step"] for e in result["history"]]
    assert [(s["name"], s["phase"]) for s in events] == [
        ("requestApproval", "scheduled"), ("requestApproval", "completed"),
        ("sendInvoice", "scheduled"), ("sendInvoice", "failed"),
        ("delay", "scheduled"), ("delay", "completed"),
        ("sendInvoice", "scheduled"), ("sendInvoice", "completed"), ("", "returned")]
    for event in events:
        line = original.splitlines()[event["at"]["line"] - 1]
        assert line[event["at"]["column"] - 1:].startswith({"delay": "retry", "": "return"}.get(event["name"], event["name"]))
    save("recovery", dict(processes=[r["process"] for r in reports], run=run, observedSeconds=elapsed,
                          gateway=delivery(state, run), artifact=started["artifact"], changedFile=source.read_text()))
    print("Two recovered waits and original source verified", flush=True)

    invoke(state, "approve", run, other["task"]["id"], failure="not open for the selected run")
    rejected = save("rejected", decide(state, other, "reject"))
    assert rejected["output"]["result"] == "Rejected" and not delivery(state, other["run"])
    invoke(state, "approve", other["run"], other["task"]["id"], failure="not open for the selected run")
    source.write_text(original.replace("15s", "1s").replace("1.0.0", "1.2.0"))
    outage = invoke(state, "start", scripts, "OUTAGE")
    decide(state, outage, "approve")
    exhausted = save("exhausted", invoke(state, "wait", outage["run"]))
    assert exhausted["output"]["result"] == "Manual intervention required"
    assert delivery(state, outage["run"]) == [("OUTAGE", 0)] * 3
    incident = invoke(state, "start", scripts, "INCIDENT")
    assert incident["artifact"] == outage["artifact"]
    fault = save("incident", decide(state, incident, "approve"))
    assert fault["status"] == "Faulted" and not fault["waiting"]
    assert "GatewayMisconfigured" in fault["history"][-1]["step"]["detail"]
    assert not delivery(state, incident["run"])
    source.write_text(original.replace('"manager"', "invoice.id"))
    invoke(state, "start", scripts, failure="fixed literal")
    source.write_text(original)
    (scripts / "duplicate.elsa").write_text(original)
    invoke(state, "start", scripts, failure="duplicate @id")
    print("PASS · pinning, rejection, wrong/stale task, exhaustion, incident and discovery", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--proof", type=pathlib.Path, help="Run the unattended regression and write reports here")
    parser.add_argument("--studio", action="store_true", help="Open the Studio inspector while making the decision")
    args = parser.parse_args()
    state = pathlib.Path(tempfile.mkdtemp(prefix="elsascript-invoice-"))
    scripts = state / "Workflows"
    shutil.copytree(ROOT / "Demo/Hosted", scripts)
    print("Local store", state, flush=True)
    if args.proof:
        try:
            proof(state, scripts, args.proof)
        finally:
            shutil.rmtree(state)
        return
    started = invoke(state, "start", scripts)
    studio = None
    if args.studio:
        app = ROOT / "ElsaScript.Studio.dll"
        if not app.exists():
            app = ROOT / "Studio/bin/Release/net10.0/ElsaScript.Studio.dll"
        studio = subprocess.Popen(["dotnet", str(app), "--runs", str(state / "inspect"), "--open"])
    try:
        print("You are the local manager for INV-1042. No invoice will be sent.")
        action = ""
        while action not in ("approve", "reject"):
            action = input("Type approve or reject, then press Return. ").strip().lower()
        next_run = decide(state, started, action)
        if next_run["waiting"]:
            print("The gateway declined the first attempt. Refresh Studio to inspect the 15-second wait.", flush=True)
            invoke(state, "wait", started["run"])
        if studio:
            input("Refresh Studio to inspect the result. Press Return here to close Studio. ")
    finally:
        if studio:
            studio.terminate()
            studio.wait(timeout=15)


if __name__ == "__main__":
    main()
