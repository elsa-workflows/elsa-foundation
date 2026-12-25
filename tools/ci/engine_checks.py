#!/usr/bin/env python3
"""Run the engine checks that no other job names, and prove that no check is left out.

An engine check is a command of essentials/tests/ActorFoundation/Native/Run/Program.cs, or of
essentials/tests/ActorFoundation/Simulation/Program.cs, which runs the engine in memory with a simulated clock. A command
that nothing runs rots without anyone noticing, so each one has to be in kernel.yml or nightly.yml, in a script under
tools/ci, or in tools/ci/actor-foundation/engine-checks.json. The proof goes by the name of the command, not by its
arguments:

  runs        Command lines, each on its own empty PostgreSQL database. A list is one check of several processes:
              {word} stands for the rest of the output line that an earlier process started with that word, and
              {directory} for a directory that the processes share.
  simulation  Command lines of the simulation.
  scripts     Scripts beside Native/Run/Program.cs. They build the project themselves, so they run one at a time.
  notRun      Commands that nothing runs, each with the reason.

Usage:
  engine_checks.py verify
  engine_checks.py run [--parallel N]     Needs a Release build of both projects, psql, and PGHOST, PGPORT, PGUSER and
                                          PGPASSWORD of a server that it may create databases on.
"""

from __future__ import annotations

import argparse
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
PROJECT = Path("essentials/tests/ActorFoundation/Native/Run")
LIST = Path("tools/ci/actor-foundation/engine-checks.json")
RUNNER = PROJECT / "bin/Release/net10.0/Kernel.Native.Run.dll"
SIMULATION = Path("essentials/tests/ActorFoundation/Simulation")
SIMULATOR = SIMULATION / "bin/Release/net10.0/Kernel.Sim.dll"
TIMEOUT_SECONDS = 1200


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


def steps_of(run: str | list[str]) -> list[str]:
    return [run] if isinstance(run, str) else run


def problems(commands: set[str], checks: dict, elsewhere: str) -> list[str]:
    """What is wrong with the list. `elsewhere` is the text of everything else that runs commands."""
    listed = {step.split()[0] for run in checks["runs"] + checks["simulation"] for step in steps_of(run)}
    not_run = set(checks["notRun"])
    covered = listed | {command for command in commands if names(elsewhere, command)}
    return (
        [f"{name}: nothing runs it. Add it to runs, or to notRun with the reason." for name in sorted(commands - covered - not_run)]
        + [f"{name}: no Program.cs has such a command." for name in sorted((listed | not_run) - commands)]
    )


def verify(checks: dict) -> int:
    sources = [ROOT / ".github/workflows/kernel.yml", ROOT / ".github/workflows/nightly.yml", *ROOT.glob("tools/ci/**/*.sh")]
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


def psql(statement: str) -> None:
    subprocess.run(["psql", "-qX", "-d", "postgres", "-v", "ON_ERROR_STOP=1", "-c", statement], check=True)


def run_check(index: int, steps: list[str], program: list[str]) -> bool:
    """Run the steps of one check in order on a fresh database, and print their output when one fails."""
    database = f"engine_check_{index}"
    connection = ";".join((
        f"Host={os.environ['PGHOST']}", f"Port={os.environ['PGPORT']}", f"Username={os.environ['PGUSER']}",
        f"Password={os.environ['PGPASSWORD']}", f"Database={database}", "SSL Mode=Disable", "GSS Encryption Mode=Disable"))
    environment = {**os.environ, "KERNEL_PREVIEW_POSTGRES": connection}
    started = time.monotonic()
    psql(f"CREATE DATABASE {database}")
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
    psql(f"DROP DATABASE {database} WITH (FORCE)")
    return verdict == "passed"


def run(checks: dict, parallel: int) -> int:
    runs = [(RUNNER, steps_of(entry)) for entry in checks["runs"]]
    runs += [(SIMULATOR, [entry]) for entry in checks["simulation"]]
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
    actions.add_parser("run").add_argument("--parallel", type=int, default=3)
    arguments = parser.parse_args()
    checks = json.loads((ROOT / LIST).read_text())
    return verify(checks) if arguments.action == "verify" else run(checks, arguments.parallel)


if __name__ == "__main__":
    sys.exit(main())
