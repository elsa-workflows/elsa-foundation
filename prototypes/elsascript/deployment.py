"""Move three callers, two versions of one child and a shared C# grandchild into a new local Elsa store."""
import argparse
import hashlib
import json
from pathlib import Path
import tempfile
from versioned import admin, ROOT
from invoice import invoke, decide


def proof(work, evidence):
    evidence.mkdir(parents=True, exist_ok=True)
    source, target = work / "build", work / "target"
    package = work / "release.elsabundle"
    parts = ["Server", "Studio", "Framework"]
    roots = ["elsa.release-" + part.lower() for part in parts]

    def save(name, value):
        (evidence / (name + ".json")).write_text(json.dumps(value, indent=2) + "\n")
        return value

    def publish(part):
        return admin(source, "publish", ROOT / "Demo/Upgrades" / ("Release" + part + ".elsa"), "Release" + part)["ArtifactId"]

    policy = admin(source, "policy", "preview")["ArtifactId"]
    checks = work / "CheckPlatforms.elsa"
    code = (ROOT / "Demo/Versioned/CheckPlatforms.elsa").read_text()
    code = 'import { GetReleasePolicy } from "workflow:release.policy@=1.0.0"\n' + code.replace(
        '    const platforms', '    const policy = GetReleasePolicy()\n    if (policy.minimumChecks != 2) return ["Held"]\n    const platforms')
    checks.write_text(code)
    old = admin(source, "publish", checks, "CheckPlatforms")["ArtifactId"]
    original = [publish(part) for part in parts]
    checks.write_text(code.replace("1.2.0", "1.3.0").replace("Windows", "macOS"))
    new = admin(source, "publish", checks, "CheckPlatforms")["ArtifactId"]
    chosen = [publish("Server"), publish("Studio"), original[2]]
    assert old != new and all(x != y for x, y in zip(original[:2], chosen[:2]))
    manifest = save("manifest", admin(source, "bundle", package, *roots))
    graph = {x["artifactId"]: x for x in manifest["artifacts"]}
    assert len(graph) == 6 and set(manifest["roots"]) == set(chosen)
    for parent, child in zip(chosen, [new, new, old]):
        assert graph[parent]["dependencies"] == [child] and graph[child]["dependencies"] == [policy]
    assert graph[policy]["dependencies"] == []
    print("PASS  three roots, two child versions and one shared C# dependency", flush=True)
    source.rename(work / "offline-builder")
    checks.unlink()
    deploy(package, target, manifest, work, evidence)


def deploy(package, target, manifest, work, evidence):
    def save(name, value):
        (evidence / (name + ".json")).write_text(json.dumps(value, indent=2) + "\n")
        return value

    digest = manifest["sha256"]
    assert hashlib.sha256(package.read_bytes()).hexdigest() == digest
    invoke(target, "deploy", package, "0" * 64, failure="digest mismatch")
    # Preserve the producer's JSON encoding while removing an entire leaf.
    content = package.read_bytes()
    start = content.index(b'{"identity":', content.index(b'"artifacts":'))
    spans = []
    decoder = json.JSONDecoder()
    text = content.decode()
    for item in json.loads(text)["artifacts"]:
        _, end = decoder.raw_decode(text, start)
        if item["identity"]["definitionId"] != "release.policy":
            spans.append(text[start:end])
        start = end + 1
    damaged = work / "missing.elsabundle"
    damaged.write_text(text[:text.index('[', text.index('"artifacts":')) + 1] + ",".join(spans) + "]}")
    invoke(target, "deploy", damaged, hashlib.sha256(damaged.read_bytes()).hexdigest(), failure="Missing bundled dependency")
    assert not target.exists()
    modified = content.replace(b"Qualify Elsa Server", b"Different approval")
    assert modified != content
    damaged.write_bytes(modified)
    invoke(target, "deploy", damaged, hashlib.sha256(modified).hexdigest(), failure="Artifact content mismatch")
    assert not target.exists()
    assert admin(target, "deploy", package, digest) == manifest
    invoke(target, "deploy", package, digest, failure="new directory")
    duplicate = work / "again.elsabundle"
    graph = {x["artifactId"]: x for x in manifest["artifacts"]}
    ids = [graph[key]["definitionId"] for key in manifest["roots"]]
    assert admin(target, "bundle", duplicate, *reversed(ids)) == manifest and package.read_bytes() == duplicate.read_bytes()
    print("PASS  fresh deployment, invalid installs refused, identical re-export after restart", flush=True)
    invoke(target, "contract", "elsa.check-platforms", failure="visible versioned workflow")
    for key in manifest["roots"]:
        entry = graph[key]
        name = entry["definitionId"]
        expected = "Windows" if name.endswith("framework") else "macOS"
        pending = save(name + "-pending", invoke(target, "launch", name))
        assert pending["artifact"] == key and pending["task"]
        assert admin(target, "children", pending["run"]) == []
        done = save(name, decide(target, pending, "approve"))
        assert done["process"] != pending["process"] and done["artifact"] == key
        assert done["output"] == {"result": ["Linux", expected]}
        for role in ["checks", "policy"]:
            children = admin(target, "children", done["run"])
            assert len(children) == 1
            child = save(name + "-" + role, invoke(target, "show", children[0]))
            assert child["parent"] == done["run"] and child["status"] == "Finished"
            assert graph[done["artifact"]]["dependencies"] == [child["artifact"]] == done["dependencies"]
            done = child
        assert done["output"]["result"]["minimumChecks"] == 2
        print("PASS ", name, expected, "with exact child and grandchild after restart", flush=True)
    (evidence / package.name).write_bytes(package.read_bytes())
    (evidence / "sha256.txt").write_text(digest + "\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--proof", type=Path)
    args = parser.parse_args()
    with tempfile.TemporaryDirectory(prefix="elsa-deploy-") as directory:
        root = Path(directory)
        proof(root, args.proof or root / "proof")
