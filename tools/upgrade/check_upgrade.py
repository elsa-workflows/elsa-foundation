#!/usr/bin/env python3
"""Check that an image goes on with databases that make_database.py saved from an earlier version. See README.md."""

import argparse
import gzip
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
from pathlib import Path
import signal
import socket
import subprocess
import sys
from threading import Thread

from elsa import DATABASES, Elsa, Postgres, run, wait_for

RUNS = """SELECT "Reference", "Status" FROM elsa_engine_actor_list WHERE "Type" = '"workflow"'"""
RUNNING, COMPLETED, CANCELLED = "0", "1", "3"


class Effects(BaseHTTPRequestHandler):
    """The outside world of the endurance test's workflows."""

    def do_POST(self):
        self.rfile.read(int(self.headers["Content-Length"] or 0))
        self.send_response(200)
        self.send_header("Content-Length", str(len(self.path)))
        self.end_headers()
        self.wfile.write(self.path.encode())

    def log_message(self, *_):
        pass


def free_port():
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        return listener.getsockname()[1]


def expect(what, actual, expected):
    if actual != expected:
        raise SystemExit(f"FAILED: {what}: expected {expected}, found {actual}.")
    print(f"ok: {what}")


def restore(container, folder):
    run("docker", "run", "--detach", "--name", container, "--network", "host", "--env", f"PGPORT={free_port()}", "--env", "POSTGRES_PASSWORD=upgrade",
        "postgres:17-alpine", "-c", "listen_addresses=127.0.0.1", "-c", "max_connections=300")
    postgres = Postgres(container)
    wait_for("PostgreSQL", 60, lambda: subprocess.run(postgres.command("pg_isready"), stdout=subprocess.DEVNULL).returncode == 0)
    for database in DATABASES:
        run(*postgres.command("createdb", database))
        dump = gzip.decompress((folder / f"{database}.sql.gz").read_bytes())
        subprocess.run(postgres.command("psql", "--dbname", database, "--quiet", "-v", "ON_ERROR_STOP=1"), check=True, input=dump, stdout=subprocess.DEVNULL)
    return postgres


def start_host(container, image, folder, postgres):
    address = f"http://127.0.0.1:{free_port()}"
    elsa, engine = (f"Host=127.0.0.1;Port={postgres.port};Username=postgres;Password=upgrade;Database={database}" for database in DATABASES)
    run("docker", "run", "--detach", "--name", container, "--network", "host", "--volume", f"{folder / 'shells.json'}:/app/shells.json:ro",
        "--env-file", folder / "hosts.env", "--env", f"ASPNETCORE_URLS={address}", "--env", "Elsa__Cluster__Membership__HostId=upgraded",
        "--env", f"ConnectionStrings__Elsa={elsa}", "--env", f"Elsa__DataProtection__EntityFrameworkCore__ConnectionString={elsa}",
        "--env", f"CShells__Shells__default__Features__WorkflowsRuntimeHosting__ConnectionString={engine}", image)
    host = Elsa(address, folder / "hosts.env")
    wait_for("the host is ready", 300, host.is_ready)
    host.sign_in()
    print("ok: the host starts")
    return host


def check(elsa, facts, status_of_runs, before):
    definition = f"design/workflows/definitions/{facts['approval']['definition']}"
    organization = elsa.ask("GET", f"{definition}/organization")
    expect("the tag of a workflow", [tag["tagId"] for tag in organization["tags"]], [facts["tag"]])
    expect("its folder", [folder["name"] for folder in organization["folderBreadcrumb"]], ["Purchasing", "Approvals"])
    expect("its versions", {version["version"]: version["restoredFromVersion"] for version in elsa.ask("GET", f"{definition}/versions")},
           {"1.0.0": None, "2.0.0": None, "3.0.0": "1.0.0"})
    expect("the favorite", [item["id"] for item in elsa.ask("GET", "design/workflows/definitions/page?favoritesOnly=true")["items"]], [facts["approval"]["definition"]])
    expect("the newer draft of a reusable activity", elsa.ask("GET", f"design/activities/drafts/{facts['draft']}")["draftId"], facts["draft"])
    expect("the saved view", [view["name"] for view in elsa.ask("GET", "design/workflows/views")["items"]], ["Finance only"])
    expect("the secret can be read", elsa.ask("POST", "secrets/erp-key/test", {})["succeeded"], True)

    tasks = elsa.open_tasks()
    expect("the open user tasks", len(tasks), 2)
    for task in tasks:
        elsa.complete(task)

    unfinished = {run_id for run_id, status in before.items() if status == RUNNING}

    def all_ended():
        still_open = {run_id for run_id, status in status_of_runs().items() if status == RUNNING} & unfinished
        for item in elsa.ask("GET", "runtime/workflows/instances?status=Running&pageSize=100"):
            # An approval waits for the event of its order. The other workflows don't listen to it.
            if item["workflowExecutionId"] in still_open and item["correlationId"]:
                elsa.ask("POST", f"workflows/http/approve/{item['correlationId']}", {})
        return not still_open

    wait_for("the unfinished runs end", 420, all_ended)
    after = status_of_runs()
    # The callers of the endurance test cancel the runs of one workflow. A run that was being cancelled is cancelled now.
    [cancelled_workflow] = [item["id"] for item in elsa.ask("GET", "design/workflows/definitions/page?searchTerm=cancellation")["items"]]

    def ended_well(run_id):
        if after.get(run_id) == CANCELLED:
            return elsa.ask("GET", f"runtime/workflows/instances/{run_id}")["instance"]["definitionId"] == cancelled_workflow
        return after.get(run_id) == COMPLETED

    expect(f"{len(unfinished)} unfinished runs ended well", [run_id for run_id in unfinished if not ended_well(run_id)], [])
    changed = [run_id for run_id in before.keys() - unfinished if after.get(run_id) != before[run_id]]
    expect(f"{len(before) - len(unfinished)} ended runs kept their status", changed, [])

    def completed(run_id):
        return status_of_runs().get(run_id) == COMPLETED

    def has_sent_new_invoice():
        return any(item["definitionId"] == facts["invoices"]["definition"] and completed(item["workflowExecutionId"])
                   for item in elsa.ask("GET", "runtime/workflows/instances?pageSize=100") if item["workflowExecutionId"] not in after)

    elsa.execute(facts["due"])
    wait_for("an old workflow runs again, and its event starts another one", 60, has_sent_new_invoice)
    elsa.execute(facts["approval"])
    wait_for("an old workflow creates a user task", 60, elsa.open_tasks)
    new_run = elsa.execute(elsa.publish("Made after the upgrade", elsa.node("write", "Elsa.WriteLine", text="new")))
    wait_for("a new workflow runs", 60, lambda: completed(new_run))
    print("ok: old workflows run again, and so does a new one")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--image", required=True, help="the Essentials image of the newer version")
    parser.add_argument("--database", required=True, type=Path, help="the folder that make_database.py made")
    parser.add_argument("--log", default="host.log", help="where the log of the host goes")
    arguments = parser.parse_args()
    signal.signal(signal.SIGTERM, lambda *_: sys.exit("Stopped."))
    folder = arguments.database.resolve()
    facts = json.loads((folder / "facts.json").read_text())

    Thread(target=ThreadingHTTPServer(("127.0.0.1", facts["effects"]), Effects).serve_forever, daemon=True).start()
    postgres_container, host_container = names = [f"elsa-upgrade-{role}-{facts['effects']}" for role in ("postgres", "host")]
    try:
        postgres = restore(postgres_container, folder)

        def status_of_runs():
            return dict(postgres.rows("engine", RUNS))

        before = status_of_runs()
        check(start_host(host_container, arguments.image, folder, postgres), facts, status_of_runs, before)
    finally:
        with open(arguments.log, "w") as log:
            subprocess.run(["docker", "logs", host_container], stdout=log, stderr=log)
        subprocess.run(["docker", "rm", "--force", "--volumes", *names], stdout=subprocess.DEVNULL)
    print("PASSED")


if __name__ == "__main__":
    main()
