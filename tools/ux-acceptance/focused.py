"""Drive the hosted focused workflow using the tested revision's composed runner."""

import argparse
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys


def selection(source, titles):
    if not re.fullmatch(r"[a-f0-9]{40}", source):
        raise ValueError("Provide the full 40-character lowercase commit SHA.")

    titles = titles.strip()
    journeys = json.loads(titles) if titles.startswith("[") else [titles]
    if not isinstance(journeys, list) or not 1 <= len(journeys) <= 3 or any(
        not isinstance(title, str) or not title.strip() for title in journeys
    ):
        raise ValueError("Provide one exact journey title or a JSON array of up to three titles.")
    if len(journeys) != len(set(journeys)):
        raise ValueError("Select each journey once.")
    return journeys


def execute(source, journeys, output):
    if subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip() != source:
        raise ValueError("The checked-out commit differs from the requested source SHA.")
    command = [sys.executable, "tools/ux-acceptance/run.py", "--output", str(output)]
    command.extend(f"--journey={title}" for title in journeys)
    os.execv(sys.executable, command)


def read_json(path):
    return json.loads(path.read_text(encoding="utf-8")) if path.is_file() else {}


def retain_attachment(attachment, output, artifacts):
    if not attachment.get("path"):
        return None
    file = Path(attachment["path"]).resolve()
    if not file.is_relative_to(output) or not file.is_file() or file.stat().st_size == 0:
        return None
    name = attachment.get("name") or ""
    if file.suffix == ".zip":
        archive = "diagnostics"
    elif file.suffix in {".png", ".json"} or (file.suffix == ".yml" and name.endswith(".aria.yml")):
        archive = "review"
    else:
        return None
    relative = file.relative_to(output)
    target = artifacts / archive / relative
    target.parent.mkdir(parents=True, exist_ok=True)
    shutil.copyfile(file, target)
    return {"name": name, "path": relative.as_posix(), "archive": archive}


def index_evidence(source, journeys, output, artifacts, runner_log, outcome, workflow_source):
    output = output.resolve()
    sys.path.insert(0, str(Path("tools/ux-acceptance").resolve()))
    try:
        from run import JOURNEYS, case_rows, required_artifacts
    finally:
        sys.path.pop(0)

    review = artifacts / "review"
    diagnostics = artifacts / "diagnostics"
    review.mkdir(parents=True)
    diagnostics.mkdir()
    shutil.copyfile(runner_log, diagnostics / "runner.log")
    for log in output.glob("*.log"):
        if log.is_file() and log.resolve().is_relative_to(output):
            shutil.copyfile(log, diagnostics / log.name)
    report_file = output / "report.json"
    report = read_json(report_file)
    if report:
        shutil.copyfile(report_file, review / report_file.name)
    playwright = read_json(output / "playwright.json")
    cases = []
    for project, title, test in case_rows(playwright):
        required = required_artifacts(title) if title in JOURNEYS else set()
        attempts = []
        for result in test.get("results", []):
            attachments = []
            for attachment in result.get("attachments", []):
                if retained := retain_attachment(attachment, output, artifacts):
                    attachments.append(retained)
            missing = required - {item["name"] for item in attachments}
            attempts.append({
                "status": result.get("status"), "retry": result.get("retry"),
                "attachments": attachments, "missingArtifacts": sorted(missing),
            })
        cases.append({"project": project, "journey": title, "status": test.get("status"), "attempts": attempts})

    index = {
        "workflowSourceSha": workflow_source,
        "requestedSourceSha": source,
        "testedSourceSha": report.get("sourceSha"),
        "journeys": journeys,
        "executionOutcome": outcome,
        "reportStatus": report.get("status"),
        "runnerErrors": not playwright or bool(playwright.get("errors")),
        "cases": cases,
    }
    (review / "index.json").write_text(json.dumps(index, indent=2) + "\n", encoding="utf-8")
    if outcome != "success":
        return
    if (
        report.get("status") != "passed"
        or any(report.get(key) != source for key in ("sourceSha", "headSha", "studioSourceSha"))
        or any(report.get(key) is not False for key in ("dirty", "studioDirty"))
    ):
        raise ValueError("The runner reported success without matching clean-source evidence.")
    if (
        not cases or len(cases) != report.get("executed")
        or any(
            case["journey"] not in journeys
            or len(case["attempts"]) != 1
            or case["attempts"][0]["missingArtifacts"]
            for case in cases
        )
    ):
        raise ValueError("The focused archives are missing required case evidence.")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("validate")
    commands.add_parser("run").add_argument("output", type=Path)
    index = commands.add_parser("index")
    index.add_argument("output", type=Path)
    index.add_argument("artifacts", type=Path)
    index.add_argument("runner_log", type=Path)
    args = parser.parse_args()
    source = os.environ["UX_PR_HEAD_SHA"]
    try:
        journeys = selection(source, os.environ["UX_FOCUSED_JOURNEYS"])
        if args.command == "validate":
            with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
                print(f"source_sha={source}", file=output)
        elif args.command == "run":
            execute(source, journeys, args.output.resolve())
        else:
            index_evidence(
                source, journeys, args.output, args.artifacts, args.runner_log,
                os.environ["UX_FOCUSED_OUTCOME"], os.environ["GITHUB_SHA"],
            )
    except ValueError as error:
        parser.exit(1, f"{error}\n")


if __name__ == "__main__":
    main()
