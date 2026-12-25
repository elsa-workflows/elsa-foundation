"""Exercise the durable release workflow locally. Every command uses a new Elsa process."""
import argparse
import json
import pathlib
import sqlite3
import tempfile

from invoice import ROOT, invoke, decide


def receipts(state, run):
    with sqlite3.connect(state / "checks.db") as db:
        return db.execute("SELECT platform,phase,process FROM checks WHERE run=? ORDER BY rowid", (run,)).fetchall()


def proof(state, scripts, evidence):
    def save(name, value):
        (evidence / (name + ".json")).write_text(json.dumps(value, indent=2) + "\n")
        return value

    def start(version, *after):
        return invoke(state, "run", scripts, "elsa.release", json.dumps(dict(version=version)), *after)

    def steps(report, name, phase):
        return [s for event in report["history"] if (s := event["step"])["name"] == name and s["phase"] == phase]

    sample = scripts / "Release.elsa"
    original = (ROOT / "Demo/Connected/Release.elsa").read_text()
    sample.write_text(original)
    first = save("checkpoint", start("4.0.0-rc.1", "qualify"))
    run = first["run"]
    assert first["task"]["reference"] == "4.0.0-rc.1" and first["status"] == "Running"
    work = steps(first, "qualify", "scheduled")
    assert [s["label"] for s in work] == ["Linux", "Windows", "macOS"]
    assert [s["path"] for s in work] == [["checks", "CheckPlatforms", f"platform[{i}]"] for i in range(3)]
    assert len({s["frame"] for s in work}) == 3 and len({s["parent"] for s in work}) == 1
    assert steps(first, "requestApproval", "scheduled")[0]["path"] == ["review"]
    assert [s["frame"] for s in steps(first, "qualify", "completed")] == [work[1]["frame"]]
    sample.write_text(original.replace("Ready for release", "CHANGED"))
    result = save("completed", decide(state, first, "approve"))
    assert first["process"] != result["process"] and first["artifact"] == result["artifact"]
    assert result["source"] == original and result["status"] == "Finished" and not result["task"]
    assert result["output"]["result"] == dict(checks=["Linux", "Windows", "macOS"], status="Ready for release", version="4.0.0-rc.1")
    assert steps(result, "qualify", "scheduled") == work
    audit = save("receipts", receipts(state, run))
    assert [(p, phase) for p, phase, _ in audit[:4]] == [
        ("Linux", "started"), ("Windows", "started"), ("Windows", "passed"), ("macOS", "started")]
    assert all(pid == first["process"] for _, _, pid in audit[:4])
    assert sorted(audit[4:]) == [("Linux", "passed", result["process"]), ("macOS", "passed", result["process"])]
    print("PASS · concurrent checks and review, bounded refill, changed helper, restart, ordered results and six callbacks", flush=True)

    sample.write_text(original)
    failing = start("FAIL")
    failed = save("failed", decide(state, failing, "approve"))
    assert failed["status"] == "Faulted" and not failed["output"] and not failed["task"]
    assert steps(failed, "parallel", "failed")[0]["causes"] == ["checks[1]", "checks[2]"]
    assert len(steps(failed, "qualify", "failed")) == 2 and len(steps(failed, "qualify", "completed")) == 1
    assert not steps(failed, "ReleaseStatus", "scheduled")
    print("PASS · both platform failures in input order after all branches settle", flush=True)

    pending = start("CANCEL")
    stopped = save("cancelled", invoke(state, "cancel", pending["run"]))
    assert stopped["status"] == "Cancelled" and not stopped["tasks"] and not stopped["output"]
    observed = receipts(state, pending["run"])
    invoke(state, "approve", pending["run"], pending["task"]["id"], failure="not open for the selected run")
    sample.write_text('''@id("agg")
workflow Test(): String {
    try {
        const failed = parallel { a: 2 / 0, b: Branch([0,2,0]) }
        return "unexpected"
    } catch (fault) {
        return fault.causes[0].path + "," + fault.causes[1].path + "," + fault.causes[2].path
    }
}
workflow Branch(items: Int[]): Int[] {
    return parallel for (item of items) limit 2 {
        delay(300ms)
        return 2 / item
    }
}
''')
    caught = save("caught", invoke(state, "run", scripts, "agg"))
    assert caught["output"]["result"] == "a,b[0],b[2]"
    sample.write_text('''import { calculateShippingCost as quote } from "Shipping@1.2.0"
@id("batch")
workflow Batch(empty: Int[]) {
    const { left, right, unused } = parallel {
        left: Prices([25,25]), right: Prices([25]), unused: Prices(empty)
    }
    return { left, right, unused }
}
workflow Prices(weights: Int[]): Int[] {
    return parallel for (weight of weights) limit 1 {
        const price = quote({ weight, country: "NL" })
        return price.cost
    }
}
''')
    priced = save("prices", invoke(state, "run", scripts, "batch", '{"empty":[]}'))
    assert priced["output"]["result"] == dict(left=[100, 100], right=[100], unused=[])
    assert len({s["frame"] for s in steps(priced, "quote", "scheduled")}) == 3
    print("PASS · catchable nested causes, repeated local calls, automatic binding, empty and duplicate items", flush=True)
    for change, error in [
            (original.replace("CheckPlatforms(version)", "CheckPlatforms(7)"), "String"),
            (original.replace("limit 2", "limit 0"), "positive integer"),
            (original.replace('return "Held"', "return ReleaseStatus(action)"), "Recursive")]:
        sample.write_text(change)
        invoke(state, "run", scripts, "elsa.release", failure=error)
    final = invoke(state, "show", pending["run"])
    assert final["status"] == "Cancelled" and final["history"] == stopped["history"]
    assert receipts(state, pending["run"]) == observed
    print("PASS · invalid calls and limits refused, cancellation survives restart, late approval refused, no later callbacks", flush=True)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--proof", type=pathlib.Path, help="write JSON snapshots to this directory")
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="elsa-release-") as directory:
        root = pathlib.Path(directory)
        scripts = root / "scripts"
        scripts.mkdir()
        target = args.proof or root / "evidence"
        target.mkdir(parents=True, exist_ok=True)
        proof(root / "state", scripts, target)
