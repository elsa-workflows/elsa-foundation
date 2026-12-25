"""Exercise release fingerprints and package installation in disposable local stores and Git repositories."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

from versioned import admin, ROOT

studio = ROOT / "ElsaScript.Studio.dll"
if not studio.exists():
    studio = ROOT / "Studio/bin/Release/net10.0/ElsaScript.Studio.dll"
cli = studio.with_name("elsascript-cli.dll")
env = dict(os.environ, GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_NOSYSTEM="1", GIT_ALLOW_PROTOCOL="file",
           GIT_AUTHOR_NAME="Fixture", GIT_AUTHOR_EMAIL="fixture@example.invalid",
           GIT_COMMITTER_NAME="Fixture", GIT_COMMITTER_EMAIL="fixture@example.invalid")


def execute(*command, reject=None):
    p = subprocess.run(command, cwd=repo, env=env, text=True, capture_output=True, timeout=100)
    if reject:
        assert p.returncode and reject in p.stderr, (command, p)
        print("Refused", reject, flush=True)
        return
    assert not p.returncode, (command, p.stderr)
    return p.stdout


def commit(message):
    execute("git", "add", "Workflows")
    execute("git", "commit", "-qm", message)
    execute("git", "push", "-q", "origin", "HEAD:main")


def pack(first):
    path = repo / ("first.elsapack" if first else "next.elsapack")
    args = ["Workflows", "--package", path] + (["--initialize"] if first else [])
    plan = json.loads(execute("dotnet", cli, "release", "pack", *args))
    execute("dotnet", cli, "release", "publish", *args)
    assert json.loads(execute("dotnet", cli, "release", "inspect", path)) == plan["manifest"]
    entry = plan["manifest"]["workflows"][0]
    assert entry["dependencies"] == [{k: contract[k] for k in ("id", "version", "artifactId", "artifactHash")}]
    if len(sys.argv) > 1:
        target = Path(sys.argv[1])
        target.mkdir(exist_ok=True, parents=True)
        (target / (path.stem + ".json")).write_text(json.dumps(plan, indent=2) + "\n")
    print("Release", entry["version"], "calls", entry["dependencies"][0]["version"], flush=True)
    return entry, ["dotnet", studio, "--install", state, path, entry["id"], plan["artifactSha256"]]


with tempfile.TemporaryDirectory(prefix="elsa-workflow-lock-") as directory:
    base = Path(directory)
    repo, state = base / "repo", base / "state"
    folder = repo / "Workflows"
    folder.mkdir(parents=True)
    execute("git", "init", "-q", "-b", "main")
    execute("git", "init", "-q", "--bare", base / "remote")
    execute("git", "remote", "add", "origin", base / "remote")
    parent = folder / "Call.elsa"
    parent.write_text('import { CheckPlatforms } from "workflow:elsa.check-platforms@1.2.0"\n'
                      '@id("git.release")\nworkflow Caller(version: String): String[] { return CheckPlatforms(version) }\n')
    original = (ROOT / "Demo/Versioned/CheckPlatforms.elsa").read_text()
    child = base / "child.elsa"
    for first in (True, False):
        child.write_text(original if first else original.replace("1.2.0", "1.3.0").replace("Windows", "macOS"))
        admin(state, "publish", child, "CheckPlatforms")
        contract = admin(state, "contract", "elsa.check-platforms")
        (folder / "checks.workflow.json").write_text(json.dumps(contract))
        commit("Update dependency to " + contract["version"])
        if first:
            before, install = pack(True)
            execute(*install)
        else:
            execute(*install, reject="Expected the locked publication")
            after, update = pack(False)
            assert before["version"] == "1.0.0" and after["version"] == "2.0.0"
            assert before["fingerprint"] != after["fingerprint"]
            execute(*update)
            published = admin(state, "contract", "git.release")
            assert published["version"] == "2.0.0"
            damaged = json.loads((repo / "next.elsapack").read_text())
            damaged["manifest"]["workflows"][0]["dependencies"][0]["version"] = "1.4.0"
            altered = repo / "altered.elsapack"
            altered.write_text(json.dumps(damaged))
            execute("dotnet", cli, "release", "inspect", altered, reject="does not match")
    print("PASS  local Git tags, dependency-only version increment, install, stale and altered pin rejection")
