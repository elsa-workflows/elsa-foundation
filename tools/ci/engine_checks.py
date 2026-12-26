#!/usr/bin/env python3
"""Run the engine checks that no other job names, and prove that no check is left out.

An engine check is a command of engine/tests/Model/Checks/Program.cs, or of
engine/tests/Simulation/Program.cs, which runs the engine in memory with a simulated clock. A command
that nothing runs rots without anyone noticing, so each one has to be in engine.yml or nightly.yml, in a script under
tools/ci, or in tools/ci/workflow-engine/engine-checks.json. The proof goes by the name of the command, not by its
arguments:

  server      Command lines that use a database server, each on its own empty database.
  nightly     More of those, which only run at night.
  once        Command lines that need no other server than PostgreSQL: they use SQLite, no database, or what only PostgreSQL has.
  simulation  Command lines of the simulation.
  scripts     Scripts beside Model/Checks/Program.cs. They build the project themselves, so they run one at a time.
  notRun      Commands that nothing runs, each with the reason.

A command line may have words with alternatives, such as checked|in-batch: it runs once for each. A list instead of a command
line is one check of several processes: {word} stands for the rest of the output line that an earlier process started with that
word, and {directory} for a directory that the processes share.

Usage:
  engine_checks.py verify
  engine_checks.py run [--nightly] [--parallel N]     Needs a Release build of both projects, and a server that it may create
                      databases on: ENGINE_PREVIEW_DATABASE (PostgreSql, SqlServer or MySql) and ENGINE_PREVIEW_POSTGRES (its
                      connection string, without a database). On SQL Server and MySQL it runs only what uses the server.
"""

from __future__ import annotations

import argparse
import itertools
import json
import os
import re
import shlex
import subprocess
import sys
import tempfile
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
PROJECT = Path("engine/tests/Model/Checks")
LIST = Path("tools/ci/workflow-engine/engine-checks.json")
RUNNER = PROJECT / "bin/Release/net10.0/Elsa.Workflows.Engine.Model.Checks.dll"
SIMULATION = Path("engine/tests/Simulation")
SIMULATOR = SIMULATION / "bin/Release/net10.0/Elsa.Workflows.Engine.Simulation.dll"
TIMEOUT_SECONDS = 1200
SERVER = "ENGINE_PREVIEW_POSTGRES"


def commands_of(program: str) -> set[str]:
    """The first argument of every `args is [...]` pattern."""
    return {name for first in re.findall(r"args is \[([^\],]*)", program) for name in re.findall(r'"([^"]+)"', first)}


def simulations_of(program: str) -> set[str]:
    """Every top-level `if (args.Contains("--..."))`. The simulation's options are read elsewhere."""
    return set(re.findall(r'^if \(args(?:\.Contains\(| is \[)"(--[^"]+)"', program, re.MULTILINE))


def names(text: str, command: str) -> bool:
    return re.search(rf"(?<![\w-]){re.escape(command)}(?![\w-])", text) is not None


def without_comments(text: str) -> str:
    return "\n".join(line for line in text.splitlines() if not line.lstrip().startswith("#"))


def checks_of(entries: list[str | list[str]]) -> list[list[str]]:
    """The steps of each check, with one check for every choice of alternatives."""
    return [
        steps
        for entry in entries
        for steps in ([entry] if isinstance(entry, list)
                      else ([" ".join(words)] for words in itertools.product(*(word.split("|") for word in entry.split()))))
    ]


def problems(commands: set[str], checks: dict, elsewhere: str) -> list[str]:
    """What is wrong with the list. `elsewhere` is the text of everything else that runs commands."""
    lists = [checks[name] for name in ("server", "nightly", "once", "simulation")]
    listed = {step.split()[0] for entries in lists for steps in checks_of(entries) for step in steps}
    not_run = set(checks["notRun"])
    covered = listed | {command for command in commands if names(elsewhere, command)}
    return (
        [f"{name}: nothing runs it. Add it to a list, or to notRun with the reason." for name in sorted(commands - covered - not_run)]
        + [f"{name}: no Program.cs has such a command." for name in sorted((listed | not_run) - commands)]
    )


def verify(checks: dict) -> int:
    sources = [ROOT / ".github/workflows/engine.yml", ROOT / ".github/workflows/nightly.yml", *ROOT.glob("tools/ci/**/*.sh")]
    sources += [ROOT / PROJECT / script.split()[0] for script in checks["scripts"]]
    elsewhere = "\n".join(without_comments(path.read_text()) for path in sources)
    commands = commands_of((ROOT / PROJECT / "Program.cs").read_text())
    commands |= simulations_of((ROOT / SIMULATION / "Program.cs").read_text())
    found = problems(commands, checks, elsewhere)
    for problem in found:
        print(f"::error file={LIST}::{problem}")
    return 1 if found else 0


def fill_in(step: str, output: str, directory: str) -> str:
    """Replace each {word} of a command line."""
    def value(match: re.Match) -> str:
        if match[1] == "directory":
            return directory
        line = re.search(rf"^{re.escape(match[1])} (.+)$", output, re.MULTILINE)
        return line[1] if line else match[0]
    return re.sub(r"\{([\w-]+)\}", value, step)


def run_check(index: int, steps: list[str], program: list[str]) -> bool:
    """Run the steps of one check in order on a fresh database, and print their output when one fails."""
    database = f"engine_check_{index}"
    manage = ["dotnet", str(RUNNER)]
    subprocess.run([*manage, "create-database", database], cwd=ROOT, check=True)
    environment = {**os.environ, SERVER: f"{os.environ[SERVER]};Database={database}"}
    started = time.monotonic()
    with tempfile.TemporaryDirectory() as directory, tempfile.TemporaryFile("w+", errors="replace") as output:
        verdict = "passed"
        for step in steps:
            output.seek(0)
            command = program + shlex.split(fill_in(step, output.read(), f"{directory}/check"))
            try:
                code = subprocess.run(command, cwd=ROOT, env=environment, stdin=subprocess.DEVNULL, stdout=output,
                                      stderr=subprocess.STDOUT, timeout=TIMEOUT_SECONDS).returncode
            except subprocess.TimeoutExpired:
                verdict = f"timed out after {TIMEOUT_SECONDS} s"
                break
            if code != 0:
                verdict = f"exit code {code}"
                break
        output.seek(0)
        text = output.read()
    line = f"{' && '.join(steps)}: {verdict} ({time.monotonic() - started:.0f} s)"
    # One print per check, so that parallel checks do not mix their output.
    print(line if verdict == "passed" else f"::group::{line}\n{text}\n::endgroup::\n::error::{line}", flush=True)
    subprocess.run([*manage, "drop-database", database], cwd=ROOT, check=True)
    return verdict == "passed"


def run(checks: dict, nightly: bool, parallel: int) -> int:
    once = os.environ.get("ENGINE_PREVIEW_DATABASE", "PostgreSql") == "PostgreSql"
    entries = checks["server"] + (checks["nightly"] if nightly else []) + (checks["once"] if once else [])
    runs = [(RUNNER, steps) for steps in checks_of(entries)]
    if once:
        runs += [(SIMULATOR, steps) for steps in checks_of(checks["simulation"])]
    with ThreadPoolExecutor(parallel) as pool:
        passed = list(pool.map(lambda index: run_check(index, runs[index][1], ["dotnet", str(runs[index][0])]), range(len(runs))))
    for script in checks["scripts"]:
        passed.append(run_check(len(passed), [f"{PROJECT}/{script}"], []))
    print(f"{passed.count(True)} of {len(passed)} engine checks passed.")
    return 0 if all(passed) else 1


def main() -> int:
    parser = argparse.ArgumentParser()
    actions = parser.add_subparsers(dest="action", required=True)
    actions.add_parser("verify")
    run_arguments = actions.add_parser("run")
    run_arguments.add_argument("--nightly", action="store_true")
    run_arguments.add_argument("--parallel", type=int, default=3)
    arguments = parser.parse_args()
    checks = json.loads((ROOT / LIST).read_text())
    return verify(checks) if arguments.action == "verify" else run(checks, arguments.nightly, arguments.parallel)


if __name__ == "__main__":
    sys.exit(main())
