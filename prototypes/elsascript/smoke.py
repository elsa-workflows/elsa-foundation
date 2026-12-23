"""Cross-process checks of the offline runner. No connections or live actions."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile

root = Path(__file__).resolve().parent
cli = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else root / "Runner/bin/Release/net10.0/elsascript-cli.dll"


def run(*args, expected=0, stdin=None):
    child = subprocess.run(["dotnet", cli, *args], cwd=root, input=stdin, text=True,
                           capture_output=True, timeout=30)
    assert child.returncode == expected, (args, child.stdout, child.stderr)
    if stdin is not None:
        return child.stdout
    return json.loads(child.stdout) if expected != 2 else child.stderr


with tempfile.TemporaryDirectory() as tmp:
    path = Path(tmp) / "run.json"
    for source in sorted((root / "examples").glob("*.elsa")):
        assert run("check", source)["valid"]
    assert run("plan", "examples/release.elsa")["activity"] == "ScriptFrame"
    assert "requestApproval" in run("catalog")["activities"]

    def current(expected=0):
        return run("show", path, expected=expected)

    def task():
        return current()["tasks"][0]["task"]

    def approve(target, who="Sipke", expected=0):
        return run("decide", path, target, who, "approved", expected=expected)

    run("run", "examples/release.elsa", "--state", path)
    first = task()
    original = path.read_bytes()
    run("run", "examples/release.elsa", "--state", path, expected=2)
    approve(first, who="Another reviewer", expected=2)
    assert path.read_bytes() == original
    run("replace", path, first, "Sipke")
    second = task()
    assert first != second
    approve(first, expected=2)
    assert task() == second
    decision = approve(second)
    assert decision["result"]["report"]["candidate"] == "RC2"
    assert decision["result"]["status"] == "approved"
    approve(second, expected=2)

    path = Path(tmp) / "recovery.json"
    run("run", "examples/release-list.elsa", "--scenario", "two-lost", "--state", path, expected=1)
    loss = current(1)
    assert len(loss["error"]["causes"]) == 2
    run("retry", path, loss["retryable"][0]["Frame"], expected=1)
    assert len(current(1)["error"]["causes"]) == 1
    run("retry", path)
    final = approve(task())
    assert sum(" start qualify " in h for h in final["history"]) == 3
    assert sum(" start independentReview " in h for h in final["history"]) == 1
    assert final["status"] == "Finished"
    assert final["PeakChecks"] == 2

    path = Path(tmp) / "cancel.json"
    run("run", "examples/release.elsa", "--state", path)
    key = task()
    assert run("cancel", path)["status"] == "Cancelled"
    approve(key, expected=2)
    edited = Path(tmp) / "edit.elsa"
    edited.write_text((root / "examples/release-list.elsa").read_text().replace("limit 2","limit 1"))
    changed = run("run", edited, "--scenario","failed")
    assert changed["PeakChecks"] == 1 and changed["result"]["status"] == "blocked"
    edited.write_text("workflow Foo() { return await something() }")
    assert "already wait" in run("check", edited, expected=2)
    assert '"status": "approved"' in run("try", stdin="1\n3\n1\n2\n")
    print("Cross-process checks passed. Five inputs, Native tree, stale/duplicate replies, recovery, cancellation, edited source and guided run.")
