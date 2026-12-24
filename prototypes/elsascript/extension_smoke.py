"""Each call starts a new process. No network or external invoice service is involved."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile

root = Path(__file__).resolve().parent
cli = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else root / "Runner/bin/Release/net10.0/elsascript-cli.dll"
demo = root / "Demo/Workflows"
calls = 0


def run(*args, expected=0):
    global calls
    child = subprocess.run(["dotnet", cli, *args], cwd=root, text=True, capture_output=True, timeout=30)
    calls += 1
    assert child.returncode == expected, (args, child.stdout, child.stderr)
    return json.loads(child.stdout) if expected != 2 else child.stderr


catalog = run("catalog")
print("Exports:", ", ".join(e["Module"] + "/" + e["Name"] + "@" + e["Version"] for e in catalog["exports"]))
result = run("run", demo / "Shipping.elsa")
assert result["result"] == {"cost": 100, "currency": "EUR", "outcome": "Oversize"}
print("PASS  alias, named inputs, scoped DI, pure function and outcome:", result["result"])


with tempfile.TemporaryDirectory() as tmp:
    def saved(name):
        return Path(tmp) / (name + ".json")

    def start(name, script=demo / "RetryInvoice.elsa"):
        path = saved(name)
        first = run("run", script, "--state", path)
        assert first["status"] == "Running" and first["waits"][0]["key"] == "invoice.receipt"
        assert first["waits"][0]["stamp"] == "INV-0042" and not first["tasks"]
        return path, first

    path, first = start("success")
    first_id = first["waits"][0]["id"]
    before = path.read_bytes()
    run("resume", path, first_id, '"not a boolean"', expected=2)
    assert before == path.read_bytes()
    for field in ("PinnedContract", "StateVersion"):
        other = saved(field)
        data = json.loads(before)
        if field == "StateVersion":
            next(iter(data["Run"]["Waits"].values()))[field] += 1
        else:
            data[field] = "different"
        other.write_text(json.dumps(data))
        assert "changed" in run("resume", other, first_id, "true", expected=2)
    print("PASS  invalid event, mismatched contract and activity state version rejected")
    ids = set()
    for index, event in enumerate(["false", "false", "true"]):
        current = run("show", path)
        assert len(current["waits"]) == 1 and current["RunId"] == first["RunId"]
        wait = current["waits"][0]["id"]
        assert wait not in ids and current["virtualMilliseconds"] == index * 10000
        ids.add(wait)
        answer = run("resume", path, wait, event)
        before = path.read_bytes()
        assert "Stale" in run("resume", path, wait, "true", expected=2)
        assert before == path.read_bytes()
    assert answer["status"] == "Finished" and not answer["waits"] and answer["result"] == "Delivered"
    for line in answer["history"]:
        print("   ", line)
    print("PASS  fresh-process recovery, distinct wait per attempt, no stale replay, two virtual delays")
    path, answer = start("exhausted")
    for _ in range(3):
        answer = run("resume", path, answer["waits"][0]["id"], "false")
    assert answer["result"] == "Delivery failed" and answer["virtualMilliseconds"] == 20000
    simple = Path(tmp) / "one.elsa"
    simple.write_text((demo / "RetryInvoice.elsa").read_text().replace("attempts: 3", "attempts: 1")
                      .replace(' exhausted {\n        return "Delivery failed"\n    }', ""))
    path, answer = start("rethrow", simple)
    answer = run("resume", path, answer["waits"][0]["id"], "false", expected=1)
    assert answer["error"]["code"] == "DeliveryFailed" and answer["virtualMilliseconds"] == 0
    path, answer = start("cancelled")
    stopped = run("cancel", path)
    assert not stopped["waits"] and stopped["status"] == "Cancelled"
    run("resume", path, answer["waits"][0]["id"], "true", expected=2)
    print("PASS  exhausted child, original fault without child, cancel and late event rejection")
print("PASS ", calls, "CLI processes")
