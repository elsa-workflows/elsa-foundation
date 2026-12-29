"""Build the independent app from a local feed. Restart for every operation and check side effects."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import sqlite3
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parent


def save(path, data):
    path.write_text(json.dumps(data, indent=2) + "\n")


def build(feed, work, destination):
    project = work / "factory"
    project.mkdir()
    for pattern in ("*.csproj", "*.cs"):
        for path in ROOT.glob(pattern):
            shutil.copyfile(path, project / path.name)
    shutil.copytree(ROOT / "Workflows", project / "Workflows")
    env = dict(os.environ, NUGET_PACKAGES=str(work / "packages"))
    config = work / "NuGet.Config"
    config.write_text("<configuration><packageSources><clear /></packageSources></configuration>")
    subprocess.run(["dotnet", "restore", "--configfile", config, "--source", feed, "-p:NuGetAudit=false"],
                   cwd=project, check=True, env=env)
    graph = json.loads((project / "obj/project.assets.json").read_text())
    assert all(v["type"] == "package" for v in graph["libraries"].values())
    assert {Path(f).resolve() for f in graph["packageFolders"]} == {(work / "packages").resolve()}
    assert {Path(f).resolve() for f in graph["project"]["restore"]["sources"]} == {feed.resolve()}
    deps = sorted(graph["libraries"])
    assert "ElsaScript.Hosting/0.11.0-innovation" in deps and "Example.Resilience/1.0.1-innovation" in deps
    assert not any(n.startswith(("ElsaScript.InvoiceHost/", "elsascript-cli/", "Example.Shipping/")) for n in deps)
    save(destination / "packages.json", deps)
    print(f"PASS  {len(deps)} NuGet dependencies, empty cache, only the local feed, no project references", flush=True)
    for edition in (1, 2):
        app = destination / f"v{edition}"
        subprocess.run(["dotnet", "publish", "-c", "Release", "--no-restore", "-o", app,
                        f"-p:PlantVersion={edition}.0.0", "-p:UseAppHost=false"], cwd=project, env=env, check=True)
        for file in ("ElsaScript.InvoiceHost.dll", "elsascript-cli.dll", "Example.Shipping.dll", "shells.json"):
            assert not (app / file).exists(), file
        for file in ("ElsaScript.Hosting.dll", "Workflows/FulfilOrder.elsa", "Workflows/Dispatch.json", "ElsaScript.Studio.Local/shells.json",
                     "wwwroot/studio/index.html", "wwwroot/_content/ElsaScript.Studio.Local/studio/modules/elsascript/module.js"):
            assert (app / file).is_file(), file
    for name in ("Manufacturer.dll", "Workflows/FulfilOrder.elsa", "ElsaScript.Hosting.dll"):
        hashes = {hashlib.sha256((destination / v / name).read_bytes()).digest() for v in ("v1", "v2")}
        assert len(hashes) == (2 if name == "Manufacturer.dll" else 1)
    shutil.rmtree(project)


def proof(apps, work, out):
    state = work / "operations"
    out.mkdir()

    def invoke(edition, command, *args, refuse=None):
        app = apps / f"v{edition}" / "Manufacturer.dll"
        p = subprocess.run(["dotnet", app, command, state, *args], cwd=work, text=True, capture_output=True, timeout=115)
        if refuse:
            assert p.returncode != 0 and refuse.lower() in p.stderr.lower(), (p.stderr, refuse)
            print("Refused", refuse, flush=True)
            return
        if p.returncode:
            raise RuntimeError(p.stderr + p.stdout)
        return json.loads(p.stdout)

    def start(edition, reference, publication):
        x = invoke(edition, "order", reference, "6")
        assert x["artifact"] == publication["parent"] and x["dependencies"] == [publication["policy"]]
        assert x["status"] == "Running" and x["task"]["reference"] == reference and x["task"]["assigneeId"] == "manager"
        steps = [e["step"] for e in x["history"]]
        checks = [s for s in steps if s["name"] == "stockOnHand" and s["phase"] == "completed"]
        assert sorted(s["path"] for s in checks) == [["frames"], ["motors"]]
        assert len([s for s in steps if s["name"] == "parallel" and s["phase"] == "completed"]) == 1
        assert not any(s["name"] in ("SourcingPolicy", "placeOrder") for s in steps)
        save(out / (reference + "-pending.json"), x)
        return x

    def decide(x, action):
        return invoke(2, action, x["run"], x["task"]["id"])

    def finish(x, publication, supplier, version):
        ref = x["task"]["reference"]
        waiting = decide(x, "approve")
        assert waiting["waiting"] and waiting["status"] == "Running", waiting
        save(out / (ref + "-retry.json"), waiting)
        result = invoke(2, "wait", x["run"])
        assert len({x["process"], waiting["process"], result["process"]}) == 3
        assert result["run"] == x["run"] and result["artifact"] == x["artifact"]
        assert result["status"] == "Finished" and not result["tasks"]
        expected = "Purchasing review" if ref == "outage" else f"{ref.upper()} confirmed by {supplier}"
        assert result["output"] == {"result": expected}, result
        save(out / (ref + ".json"), result)
        children = [e["step"]["childRun"] for e in result["history"] if e["step"]["childRun"]]
        assert len(children) == 1, children
        child = invoke(2, "show", children[0])
        assert child["parent"] == x["run"] and child["artifact"] == publication["policy"] and child["version"] == version
        assert child["status"] == "Finished" and child["output"]["result"] == {"supplier": supplier}
        save(out / (ref + "-policy.json"), child)
        print(f"PASS  {ref} resumed after approval and retry, policy {version}, {expected}", flush=True)

    old = invoke(1, "deploy")
    assert old["edition"] == 1 and old["version"] == "1.0.0"
    assert old == invoke(1, "deploy")
    held = start(1, "po-1041", old)
    other = start(1, "po-1040", old)
    new = invoke(2, "deploy")
    assert new["edition"] == 2 and new["version"] == "2.0.0"
    assert old["parent"] != new["parent"] and old["policy"] != new["policy"]
    assert new == invoke(2, "deploy")
    save(out / "deployments.json", [old, new])
    invoke(2, "approve", held["run"], other["task"]["id"], refuse="not open for the selected run")
    rejected = decide(other, "reject")
    assert rejected["artifact"] == old["parent"] and rejected["output"] == {"result": "Rejected"}
    save(out / "rejected.json", rejected)
    invoke(2, "approve", other["run"], other["task"]["id"], refuse="not open for the selected run")
    finish(held, old, "Foundry North", "1.0.0")
    finish(start(2, "po-1042", new), new, "Foundry West", "1.1.0")
    short = invoke(2, "order", "po-1043", "24")
    assert short["output"] == {"result": "Backordered"} and not short["tasks"]
    save(out / "shortage.json", short)
    finish(start(2, "outage", new), new, "Foundry West", "1.1.0")
    with sqlite3.connect(state / "supplier.db") as db:
        receipts = db.execute("SELECT order_id, supplier, units, accepted FROM requests ORDER BY rowid").fetchall()
    assert receipts == [(ref, supplier, 6, accepted)
                        for ref, supplier in [("po-1041", "Foundry North"), ("po-1042", "Foundry West"), ("outage", "Foundry West")]
                        for accepted in (0, 0 if ref == "outage" else 1)], receipts
    save(out / "supplier.json", receipts)
    print("PASS  no supplier calls after rejection or shortage, two distinct attempts per approved order, exactly two accepted", flush=True)
    folder = apps / "v2" / "Workflows"
    duplicate = folder / "Extra.elsa"
    shutil.copyfile(folder / "FulfilOrder.elsa", duplicate)
    try:
        invoke(2, "deploy", refuse="Duplicate @id")
    finally:
        duplicate.unlink()
    invoke(1, "deploy", refuse="version higher")
    assert new == invoke(2, "deploy")
    print("PASS  repeat deployment and refused downgrade preserve the current publication", flush=True)


if __name__ == "__main__":
    if not __debug__:
        raise SystemExit("Run without Python optimization so proof assertions are enabled.")
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--feed", type=Path, default=ROOT.parent / "packages")
    parser.add_argument("--output", required=True, type=Path, help="New directory for the two published apps and proof records")
    args = parser.parse_args()
    destination = args.output.resolve()
    destination.mkdir(parents=True)
    with tempfile.TemporaryDirectory() as temp:
        build(args.feed.resolve(), Path(temp), destination)
    with tempfile.TemporaryDirectory() as temp:
        proof(destination, Path(temp), destination / "orders")
