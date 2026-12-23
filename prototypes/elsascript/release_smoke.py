"""Disposable local Git release journey. No external repositories or credentials."""
import concurrent.futures
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile

root = Path(__file__).resolve().parent
cli = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else root / "Runner/bin/Release/net10.0/elsascript-cli.dll"
env = dict(os.environ, GIT_CONFIG_GLOBAL=os.devnull, GIT_CONFIG_NOSYSTEM="1",
           GIT_AUTHOR_NAME="Fixture", GIT_AUTHOR_EMAIL="fixture@example.invalid",
           GIT_COMMITTER_NAME="Fixture", GIT_COMMITTER_EMAIL="fixture@example.invalid", GIT_ALLOW_PROTOCOL="file")


def execute(folder, *args, status=0):
    p = subprocess.run(args, cwd=folder, env=env, capture_output=True, text=True, timeout=60)
    assert p.returncode == status, (args, p.returncode, p.stdout, p.stderr)
    return (p.stdout if status == 0 else p.stderr).strip()


def git(*args, at=None):
    return execute(at or repo, "git", *args)


def commit(message):
    git("add", "Workflows")
    git("commit", "-qm", message)
    git("push", "-q", "origin", "HEAD:main")


def release(cmd, *args, at=None, reject=None):
    result = execute(at or repo, "dotnet", cli, "release", cmd, *args, status=2 if reject else 0)
    if reject:
        assert reject.lower() in result.lower(), (result, reject)
        return
    return json.loads(result)


def versions(plan):
    return {entry["id"]: entry["version"] for entry in plan["manifest"]["workflows"]}


with tempfile.TemporaryDirectory() as tmp:
    base = Path(tmp)
    repo, remote, retry = base / "source", base / "history.git", base / "retry"
    git("init", "--bare", "-q", "-b", "main", remote, at=base)
    git("clone", "-q", remote, repo, at=base)
    folder = repo / "Workflows"
    folder.mkdir()
    script = folder / "release.elsa"
    data = folder / "example.json"
    original = '@id("elsa.release")\n' + (root / "examples/release.elsa").read_text()
    script.write_text(original)
    data.write_text('{"definitionId":"example","version":"2.1.0","state":{"rootActivity":{"nodeId":"start","activityVersionId":"demo@1","inputs":[],"outputs":[]}}}')
    commit("application")
    git("tag", "-a", "v4.2.0", "-m", "Original application release")
    git("push", "-q", "origin", "refs/tags/v4.2.0")
    application = git("rev-parse", "v4.2.0")
    first = ("Workflows", "--initialize", "--app-tag", "v4.2.0")
    release("plan", "Workflows", reject="--initialize")
    release("plan", "Workflows", "--app-tag", "missing", reject="missing application")
    planned = release("plan", *first)
    assert versions(planned) == {"elsa.release": "1.0.0", "example": "2.1.0"}
    package = base / "v1.elsapack"
    args = (*first, "--package", package)
    assert release("pack", *args) == planned
    assert git("tag", "-l", at=remote) == "v4.2.0"
    git("clone", "-q", "--no-tags", remote, retry, at=base)
    with concurrent.futures.ThreadPoolExecutor(2) as pool:
        results = list(pool.map(lambda p: release("publish", *args, at=p), (repo, retry)))
    assert all(r["published"] and r["tag"] == "elsa/releases/000001" for r in results)
    assert git("rev-parse", "v4.2.0", at=remote) == application
    assert git("tag", "-l", at=repo) == "v4.2.0"
    raw = json.loads(git("tag", "-l", "elsa/releases/000001", "--format=%(contents)", at=remote))
    assert raw["manifest"] == planned["manifest"] and raw["artifactSha256"] == planned["artifactSha256"]
    assert git("rev-parse", "elsa/releases/000001^{}", at=remote) == git("rev-parse", "HEAD")
    assert release("publish", *args, at=retry)["replay"]
    print("PASS  initialize, app tag intact, concurrent publish, one tag, retry from no-tags clone")
    script.write_text("// only a comment\n" + original.replace("24h", "1440m"))
    script = script.rename(folder / "renamed.elsa")
    commit("cosmetic")
    assert versions(release("plan", "Workflows"))["elsa.release"] == "1.0.0"
    script.write_text(original.replace('"linux"', '"ubuntu"'))
    commit("change the reachable helper")
    assert versions(release("plan", "Workflows"))["elsa.release"] == "2.0.0"
    release("publish", "Workflows", "--package", package, reject="differs")
    release("plan", "Workflows", "--app-tag", "v4.2.0", reject="does not point")
    script.write_text('@version("1.0.0")\n' + original.replace("24h", "48h"))
    commit("missed explicit bump")
    release("plan", "Workflows", reject="greater than 1.0.0")
    script.write_text('@version("1.1.0")\n' + original.replace("24h", "48h"))
    data.unlink()
    commit("explicit bump")
    second = ("Workflows", "--package", base / "v2.elsapack")
    assert versions(release("pack", *second)) == {"elsa.release": "1.1.0"}
    release("publish", *second)
    assert release("publish", *args, at=retry)["replay"]
    release("plan", "Workflows", at=retry, reject="stale")
    data.write_text('{"definitionId":"example","rootActivity":{"nodeId":"changed","activityVersionId":"demo@1"}}')
    commit("restore JSON workflow after removal")
    assert versions(release("plan", "Workflows"))["example"] == "3.0.0"
    print("PASS  normalized source, helper dependency, explicit conflicts, stale package/commit, removed ID")
    (folder / "dup.elsa").write_text(original)
    commit("duplicate")
    release("plan", "Workflows", reject="duplicate workflow")
    git("tag", "elsa/releases/000004", at=repo)
    git("push", "-q", "origin", "refs/tags/elsa/releases/000004")
    release("plan", "Workflows", reject="history gap")
    release("plan", "Workflows", "--remote", "missing", "--initialize", reject="failed")
    assert release("inspect", package, "--sha256", planned["artifactSha256"], at=base) == planned["manifest"]
    release("inspect", package, "--sha256", "0"*64, reject="differs", at=base)
    bad = base / "bad.elsapack"
    bad.write_text(package.read_text().replace("24h", "96h"))
    release("inspect", bad, reject="does not match", at=base)
    state = base / "pinned.json"
    pinned = json.loads(execute(base, "dotnet", cli, "run", package, "--entry", "elsa.release", "--state", state))
    assert pinned["tasks"] and "24h" in state.read_text() and "48h" not in state.read_text()
    print("PASS  duplicate ID, history gap, missing remote, altered package, offline pinned Native run")
