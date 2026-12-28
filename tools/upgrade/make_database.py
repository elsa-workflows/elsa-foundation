#!/usr/bin/env python3
"""Fill the databases of an Elsa version, and save them for check_upgrade.py. See README.md."""

import argparse
import json
import os
from pathlib import Path
import re
import shutil
import signal
import subprocess
import sys
import time

from elsa import DATABASES, Elsa, Postgres, literals, run, wait_for, workflow_state

REPOSITORY = Path(__file__).resolve().parents[2]


def fill(elsa):
    """Stores what the endurance test doesn't: a library, a secret, user tasks and reusable activities."""
    folder = elsa.ask("POST", "design/workflows/folders", {"name": "Purchasing"})["id"]
    child = elsa.ask("POST", "design/workflows/folders", {"name": "Approvals", "parentId": folder})["id"]
    tag = elsa.ask("POST", "design/workflows/tags", {"name": "Finance"})["id"]
    elsa.ask("POST", "design/workflows/views", {"name": "Finance only", "query": {"folderId": folder, "includeDescendants": True}})
    elsa.ask("POST", "secrets", {"name": "erp-key", "value": "a value that only the encryption key of the hosts can read"})

    approval = publish_approval(elsa)
    definition = f"design/workflows/definitions/{approval['definition']}"
    elsa.ask("PUT", f"{definition}/favorite", {})
    elsa.ask("PUT", f"{definition}/organization", {"tags": [{"tagId": tag}], "revision": elsa.ask("GET", f"{definition}/organization")["revision"]})
    elsa.ask("POST", "design/workflows/definitions/move", {"definitionIds": [approval["definition"]], "folderId": child})
    # A second version, and a third one that restores the first.
    elsa.ask("POST", "design/workflows/versions/ingest", {"definitionId": approval["definition"], "state": workflow_state(elsa.node("write", "Elsa.WriteLine", text="Approved"))})
    elsa.ask("POST", f"design/workflows/versions/{approval['version']}/restore", {})
    for _ in range(3):
        elsa.execute(approval)
    elsa.complete(wait_for("three user tasks", 60, lambda: len(tasks := elsa.open_tasks()) == 3 and tasks)[0])

    elsa.execute(elsa.publish("Fails on purpose", elsa.sequence(elsa.node("fail", "Elsa.Fault", message="Out of paper"))))
    due, invoices, draft = publish_invoices(elsa)
    for _ in range(3):
        elsa.execute(due)
    return {"tag": tag, "approval": approval, "due": due, "invoices": invoices, "draft": draft}


def publish_approval(elsa):
    """A workflow that waits for a person, who answers in a form."""
    elsa.ask("POST", "runtime/user-task-forms", {
        "id": "purchase", "version": "1", "name": "Purchase", "provider": "elsa.basic-forms/1",
        "fields": [{"key": "Note", "label": "Note", "kind": "multiline", "required": True, "readOnly": False}]})
    return elsa.publish("Purchase approval", elsa.node(
        "review", "Elsa.CreateUserTask", Title="Review the purchase", AssigneeId=elsa.ask("GET", "runtime/user-task-identity")["userId"],
        Actions=["Approve", "Reject"], FormId="purchase", FormVersion="1"))


def publish_invoices(elsa):
    """
    Two workflows: the first publishes an event, which starts the second. That one uses a reusable activity with a published
    version and a newer draft, and records its values.
    """
    sequence = elsa.ask("GET", f"design/activities/versions/{elsa.activity('Elsa.Sequence')}")
    done = next(outcome["referenceKey"] for outcome in sequence["contract"]["outcomes"] if outcome["name"] == "Done")
    recipient = {"referenceKey": "recipient", "name": "Recipient", "type": {"alias": "String", "collectionKind": "Single"},
                 "storageDriverKey": "elsa.json", "isRequired": False, "isNullable": False}
    created = elsa.ask("POST", "design/activities/definitions", {
        "displayName": "Send invoice", "category": "Finance", "layout": [], "activityPresentation": [],
        "contract": {"contractSchemaVersion": "1", "inputs": [recipient], "outputs": [], "outcomes": [{"referenceKey": "done", "name": "Done", "isEmitted": True}]},
        "provider": {"providerKey": "elsa.activity-graph", "schemaVersion": "2", "payload": {
            "rootActivity": elsa.sequence(elsa.node("write", "Elsa.WriteLine", text="Sent")), "variables": [], "outputMappings": [],
            "outcomeMappings": [{"sourceOutcomeReferenceKey": done, "boundaryOutcomeReferenceKey": "done"}]}}})

    draft = f"design/activities/drafts/{created['draft']['draftId']}"
    expected = {"expectedDraftRevision": elsa.ask("GET", draft)["revision"], "expectedDefinitionHeadVersionId": None}
    review = elsa.ask("POST", f"{draft}/publication-preflight", expected)
    published = elsa.ask("POST", f"{draft}/publish", expected | {
        "version": review["minimumVersion"], "reviewToken": review["reviewToken"], "idempotencyKey": "send-invoice"})
    version = published["outcome"]["definitionVersionId"]
    newer = elsa.ask("POST", f"design/activities/definitions/{created['definition']['definitionId']}/drafts", {"sourceVersionId": version})

    send = {"nodeId": "send", "activityVersionId": version, "inputs": literals({"recipient": "finance@example.com"}), "outputs": []}
    invoices = elsa.publish("Send invoices", elsa.sequence(elsa.node("due", "Elsa.Event", EventName="invoice-due", CanStartWorkflow=True), send), valueRecording={})
    due = elsa.publish("Invoice is due", elsa.sequence(elsa.node("publish", "Elsa.PublishEvent", EventName="invoice-due")))
    return due, invoices, newer["draftId"]


def containers(*filters):
    return set(run("docker", "ps", *(f"--filter={name}" for name in filters), "--format", "{{.Names}}").split())


def save(postgres, output):
    for database in DATABASES:
        with open(output / f"{database}.sql", "w") as dump:
            subprocess.run(postgres.command("pg_dump", "--no-owner", "--no-privileges", database), check=True, stdout=dump)
    # The workflows of the endurance test send their effects to this port.
    port = re.search(r"http://127\.0\.0\.1:(\d+)/effects", (output / "elsa.sql").read_text())[1]
    run("gzip", "-9", "--no-name", *(output / f"{database}.sql" for database in DATABASES))
    return int(port)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--image", required=True, help="the Essentials image that fills the databases, of the same commit as this checkout")
    parser.add_argument("--output", required=True, type=Path, help="a new folder")
    parser.add_argument("--minutes", type=float, default=4, help="how long the hosts work before the databases are saved")
    arguments = parser.parse_args()
    signal.signal(signal.SIGTERM, lambda *_: sys.exit("Stopped."))
    output = arguments.output.resolve()
    output.mkdir(parents=True)

    work = output / "endurance"
    # A later check must still find the runs that ended, so they stay for ten years.
    endurance = subprocess.Popen(
        ["dotnet", "run", "-c", "Release", "--project", REPOSITORY / "tools/endurance", "--", "--image", arguments.image, "--output", work,
         "--faults", "none", "--rate", "3", "--duration", "01:00:00", "--retention", "3650.00:00:00"], start_new_session=True)

    def load_started():
        if endurance.poll() is not None:
            raise SystemExit("FAILED: the endurance test ended.")
        return (work / "events.log").exists() and "Load and faults for" in (work / "events.log").read_text()

    try:
        wait_for("the hosts of the endurance test", 900, load_started)
        hosts = containers("name=elsa-endurance-", f"volume={work / 'shells.json'}")
        postgres = containers("name=elsa-endurance-") - hosts
        if len(postgres) != 1:
            raise SystemExit("FAILED: another endurance test runs on this machine.")
        elsa = Elsa(f"http://127.0.0.1:{min(hosts).rsplit('-', 1)[1]}", work / "hosts.env")
        elsa.sign_in()
        facts = fill(elsa)
        time.sleep(arguments.minutes * 60)

        # All hosts stop at once, in the middle of their work, as when the power fails.
        run("docker", "pause", *hosts)
        time.sleep(3)
        facts["effects"] = save(Postgres(*postgres), output)
        (output / "facts.json").write_text(json.dumps(facts, indent=2) + "\n")
        for file in ("hosts.env", "shells.json"):
            shutil.copy(work / file, output)
    finally:
        # The first signal ends the load, and the second one the run, which removes its containers.
        for _ in range(2):
            if endurance.poll() is None:
                os.killpg(endurance.pid, signal.SIGTERM)
                time.sleep(2)
        endurance.wait(120)

    shutil.rmtree(work)
    print(f"Saved in {output}.")


if __name__ == "__main__":
    main()
