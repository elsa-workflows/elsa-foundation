"""A separate process for each publication, run, decision and inspection."""
import argparse
import json
import subprocess
import tempfile
from pathlib import Path
from invoice import DLL, ROOT, invoke, decide
from composition import receipts


def admin(state, operation, *args):
    p = subprocess.run(["dotnet", DLL, operation, state, *args], capture_output=True, text=True, timeout=100)
    if p.returncode:
        raise RuntimeError(p.stderr)
    return json.loads(p.stdout.strip().splitlines()[-1])


def proof(work, output, scenario):
    state = work / "state"
    folder = work / "parent"
    folder.mkdir()
    parent = folder / "Release.elsa"
    parent.write_text((ROOT / "Demo/Versioned/Release.elsa").read_text())
    child = work / "CheckPlatforms.elsa"
    original = (ROOT / "Demo/Versioned/CheckPlatforms.elsa").read_text()
    child.write_text(original)

    def save(name, value):
        (output / (name + ".json")).write_text(json.dumps(value, indent=2) + "\n")
        return value

    def publish():
        record = admin(state, "publish", child, "CheckPlatforms")
        print("Published", record["ArtifactId"][:10], flush=True)
        return record["ArtifactId"]

    def verify_child(name, result, artifact):
        steps = [e["step"] for e in result["history"] if e["step"]["childRun"]]
        assert len(steps) == 1
        children = admin(state, "children", result["run"])
        assert children == [steps[0]["childRun"]], children
        found = save(name, invoke(state, "show", children[0]))
        assert found["parent"] == result["run"] and found["artifact"] == artifact
        assert result["dependencies"] == [artifact] and found["run"] != result["run"]
        return found

    def start():
        return invoke(state, "run", folder, "elsa.versioned-release", '{"version":"4.0"}')

    if scenario == "interop":
        policy = admin(state, "policy", "preview")
        result = save("policy-parent", invoke(state, "run", ROOT / "Demo/Policy", "check.policy"))
        assert result["output"] == {"result": "preview"}
        found = verify_child("policy-child", result, policy["ArtifactId"])
        assert found["output"] == {"result": {"minimumChecks": 2, "channel": "preview"}}
        assert found["source"] == "" and found["origin"] == "External workflow"
        print("PASS  independent C# executable, typed result and linked history")
    elif scenario == "pin":
        first = publish()
        save("contract-12", admin(state, "contract", "elsa.check-platforms"))
        held = save("before", start())
        assert held["task"] and held["dependencies"] == [first]
        assert admin(state, "children", held["run"]) == []
        child.write_text(original.replace("1.2.0", "1.3.0").replace('"Windows"', '"macOS"'))
        second = publish()
        save("contract-13", admin(state, "contract", "elsa.check-platforms"))
        assert first != second
        old = save("parent-12", decide(state, held, "approve"))
        assert old["process"] != held["process"] and old["artifact"] == held["artifact"]
        assert old["output"] == {"result": ["Linux", "Windows"]}, old
        old_child = verify_child("child-12", old, first)
        assert old_child["version"] == "1.2.0"
        fresh = save("fresh-12", invoke(state, "launch", "elsa.versioned-release", '{"version":"4.0"}'))
        assert fresh["artifact"] == held["artifact"] and fresh["version"] == "1.0.0"
        fresh_result = save("fresh-completed", decide(state, fresh, "approve"))
        assert fresh_result["output"] == old["output"]
        verify_child("fresh-child", fresh_result, first)
        later = start()
        assert later["version"] == "2.0.0"
        assert later["source"] == held["source"] and later["artifact"] != held["artifact"]
        current = save("parent-13", decide(state, later, "approve"))
        assert current["output"] == {"result": ["Linux", "macOS"]}
        new_child = verify_child("child-13", current, second)
        assert new_child["version"] == "1.3.0"
        for run in (old_child, new_child):
            log = save("audit-" + run["version"], receipts(state, run["run"]))
            assert sorted((p, action) for p, action, _ in log) == sorted(
                (p, action) for p in run["output"]["result"] for action in ("started", "passed"))
        print("PASS  upgrade before invocation, restart, original child retained on resume and fresh launch, unchanged caller republished, one child per call")
    elif scenario == "cancel":
        child.write_text(original.replace("const platforms", "delay(2m)\n    const platforms"))
        artifact = publish()
        parent.write_text('''import { CheckPlatforms } from "workflow:elsa.check-platforms@=1.2.0"
import { requestApproval } from "HumanTasks"
@id("elsa.versioned-release")
workflow Release(version: String) {
    return parallel {
        checks: CheckPlatforms(version),
        review: requestApproval({title: "Wait for release", assignee: "manager"})
    }
}''')
        held = start()
        children = admin(state, "children", held["run"])
        assert len(children) == 1
        pending = invoke(state, "show", children[0])
        assert pending["status"] == "Running" and pending["artifact"] == artifact
        cancelled = save("cancel-parent", invoke(state, "cancel", held["run"]))
        child_run = save("cancel-child", invoke(state, "wait", children[0]))
        assert child_run["parent"] == held["run"] and cancelled["status"] == child_run["status"] == "Cancelled"
        assert not child_run["output"] and not cancelled["task"]
        print("PASS  cancellation reaches the waiting child across processes")
    else:
        child.write_text('@id("elsa.check-platforms")\n@version("1.2.0")\nworkflow CheckPlatforms(version: String): Int { return 1 / 0 }')
        artifact = publish()
        template = 'import { CheckPlatforms } from "workflow:elsa.check-platforms@=1.2.0"\n@id("test")\nworkflow Caller() { return CheckPlatforms("4") }'
        for change, message in [(template.replace('("4")', '(42)'), "String"), (template.replace("=1.2.0", "=1.1.0"), "No compatible"),
                                (template.replace("=1.2.0", "2.0.0"), "No compatible")]:
            parent.write_text(change)
            invoke(state, "run", folder, "test", failure=message)
        child.write_text(child.read_text().replace("1 / 0", "1"))
        invoke(state, "publish", child, "CheckPlatforms", failure="higher than")
        parent.write_text(template)
        failed = save("failed-parent", invoke(state, "run", folder, "test"))
        assert failed["status"] == "Faulted" and not failed["output"]
        assert any("ChildFaulted" in (e["step"]["detail"] or "") for e in failed["history"])
        assert verify_child("failed-child", failed, artifact)["status"] == "Faulted"
        print("PASS  exact version, incompatible versions, type errors, immutable version and terminal child failure")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--proof", type=Path)
    parser.add_argument("--case", choices=["pin", "failure", "cancel", "interop"])
    args = parser.parse_args()
    for case in ([args.case] if args.case else ["pin", "failure", "cancel", "interop"]):
        with tempfile.TemporaryDirectory(prefix="elsa-versioned-") as directory:
            root = Path(directory)
            evidence = args.proof or root / "proof"
            evidence.mkdir(parents=True, exist_ok=True)
            proof(root, evidence, case)
