"""Exercise the installed test command with isolated local packages and no application server."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parent.parent


def proof(feed, output, work):
    env = {k: v for k, v in os.environ.items() if not k.startswith("ELSASCRIPT_")}
    env.update(HOME=str(work), DOTNET_CLI_HOME=str(work), DOTNET_NOLOGO="1",
               DOTNET_CLI_TELEMETRY_OPTOUT="1", NUGET_PACKAGES=str(work / "cache"))
    config = work / "offline.config"
    config.write_text("<configuration><packageSources><clear /></packageSources></configuration>")
    subprocess.run(["dotnet", "tool", "install", "ElsaScript.Cli", "--version", "0.15.0-innovation",
                    "--tool-path", work / "bin", "--configfile", config, "--add-source", feed],
                   env=env, cwd=work, check=True, timeout=160)
    cli = work / "bin" / ("elsascript.exe" if os.name == "nt" else "elsascript")
    folder = work / "plant"
    folder.mkdir()
    for path in ["Finance.elsa", "Finance.tests.json"]:
        shutil.copy(ROOT / "RemotePlant" / path, folder)

    def invoke(*args, code=0, keys=""):
        run = subprocess.run([cli, *args], env=env, cwd=folder, text=True, capture_output=True, input=keys, timeout=60)
        assert run.returncode == code, (args, run.returncode, run.stdout, run.stderr)
        return run.stdout

    def snapshot():
        return {p.relative_to(folder): hashlib.sha256(p.read_bytes()).digest()
                for p in (folder / ".elsa").rglob("*") if p.is_file()}

    test = ["test", "Finance.elsa"]
    assert "restore" in json.loads(invoke(*test, "--json", code=2))["error"]
    assert not (folder / ".elsa").exists()
    invoke("restore", "Finance.elsa", "--source", feed, "--trust")
    before = snapshot()
    first = invoke(*test, "--json")
    assert first == invoke(*test, "--json")
    (output / "results.json").write_text(json.dumps(json.loads(first), indent=2))
    results = json.loads(first)
    assert results["passed"] == 6 and results["failed"] == 0
    cases = {item["name"]: item for item in results["results"]}
    retry = cases["retry"]
    assert retry["elapsedMs"] == 86403020
    assert [s["replyAtMs"] for s in retry["steps"][:2]] == [20, 5]
    assert [s["call"]["atMs"] for s in retry["steps"] if s["call"]["name"] == "placeOrder"] == [86400020, 86403020]
    assert not any(s["call"]["name"] == "placeOrder" for s in cases["declined"]["steps"])
    assert [s["fault"] for s in cases["unavailable"]["steps"][-2:]] == ["Offline", "Offline"]
    print("PASS  six cases, byte-identical repeat, parallel replies, finance, retry and exhaustion", flush=True)

    trace = invoke(*test, "--case", "retry", "--trace")
    assert "1/1 passed" in trace and "Finance.elsa:40:26 +86403020 ms" in trace
    (output / "retry.txt").write_text(trace)
    paused = invoke(*test, "--case", "retry", "--break", "placeOrder", keys="n\nc\n")
    assert paused.count("Paused in retry") == 2 and "1/1 passed" in paused
    (output / "breakpoint.txt").write_text(paused)
    stepped = invoke(*test, "--case", "threshold", "--break", "SourcingPolicy", keys="n\nc\n")
    assert "Paused in threshold at Finance.elsa:40:26" in stepped
    invoke(*test, "--case", "threshold", "--break", "placeOrder", keys="q\n", code=2)
    invoke(*test, "--case", "missing", "--json", code=2)
    invoke(*test, "--target", "live", "--json", code=2)
    invoke(*test, "--break", "placeOrder", "--json", code=2)
    print("PASS  trace, breakpoint, next call, continue, quit and option checks", flush=True)

    def threshold():
        return json.loads((folder / "Finance.tests.json").read_text())[2]

    invalid = []
    for edit, message in [
        (lambda c: c["calls"].pop(), "Unexpected call"),
        (lambda c: c["calls"].append(c["calls"][0]), "Missing call"),
        (lambda c: c["calls"][0].update(args=["gear"]), "Expected stockOnHand"),
        (lambda c: c["calls"][0].update(returns="broken"), "Invalid response"),
        (lambda c: c["calls"][2].update(atMs=25), "Expected requestApproval"),
        (lambda c: c.update(result="wrong"), "Expected result"),
        (lambda c: c.update(elapsedMs=500), "Expected 500 ms"),
        (lambda c: c["inputs"].update(units="five"), "Invalid inputs"),
    ]:
        case = threshold()
        case["name"] = message
        edit(case)
        invalid.append(case)
    other = folder / "negative.json"
    other.write_text(json.dumps(invalid + [threshold()]))
    failures = json.loads(invoke(*test, "--cases", other, "--json", code=1))
    assert failures["failed"] == len(invalid) and failures["passed"] == 1
    for case, report in zip(invalid, failures["results"]):
        assert case["name"] in report["error"], report
    assert failures["results"][0]["failure"]["line"] == 40
    (output / "failures.json").write_text(json.dumps(failures, indent=2))
    for malformed in [[threshold(), threshold()], [dict(threshold(), typo=1)], [], [None]]:
        other.write_text(json.dumps(malformed))
        invoke(*test, "--cases", other, "--json", code=2)
    print("PASS  unexpected, missing and malformed calls, argument, time, input and result assertions", flush=True)

    source = folder / "Finance.elsa"
    source.write_text(source.read_text().replace("amount > 10000", "amount >= 10000"))
    changed = invoke(*test, "--case", "threshold", code=1)
    assert "Finance.elsa:31:25" in changed and "Expected SourcingPolicy" in changed and "finance" in changed
    (output / "regression.txt").write_text(changed)
    assert before == snapshot()
    print("PASS  changed threshold caught at line 31, live files unchanged", flush=True)

    (folder / "Clock.elsa").write_text('workflow Clock() { delay(3d); return "done" }')
    (folder / "Clock.tests.json").write_text(json.dumps([
        dict(name="timer", inputs={}, calls=[], result="done", elapsedMs=259200000)]))
    assert json.loads(invoke("test", "Clock.elsa", "--json"))["passed"] == 1
    assert before == snapshot()
    print("PASS  three days of Native timers with no real wait", flush=True)


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Enable assertions.")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--feed", type=Path, default=ROOT / "packages")
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    args.output.mkdir(parents=True)
    with tempfile.TemporaryDirectory() as work:
        proof(args.feed.resolve(), args.output.resolve(), Path(work))
