#!/usr/bin/env python3
"""Run the test projects a worktree's changes can affect, on a developer machine (spec 1251).

The selection is CI's: affected_tests.py decides which test projects the changed paths reach, and test-tiers.json says
which of them are PR tier. The changed paths are everything between the merge base with the PR base and the working
tree: committed, staged, unstaged and untracked.

The run is built for several sessions sharing one machine:

- restore runs in locked mode, as in CI, so it never rewrites a packages.lock.json;
- the selected projects are built once, through a generated solution filter, while this run holds a machine-wide
  build slot; other runs wait for it instead of building beside it;
- each test project then runs with `--no-build` under a machine-wide test slot, with CI's blame hang timeout for a
  single hung test and a wall-clock cap for the whole project.

Usage:
  local_tests.py [--base <ref>] [--tier pr|full] [--all] [--only <text>]... [--filter <expression>] [--select-only]
                 [--update-locks] [--configuration Debug|Release] [--no-fetch] [--summary <file>] [--out <dir>]
  local_tests.py --self-test

See docs/contributing/merging.md#local-affected-tests.
"""

from __future__ import annotations

import argparse
import json
import os
import re
import shlex
import shutil
import signal
import subprocess
import sys
import tempfile
import threading
import time
import uuid
import xml.etree.ElementTree as ET
from collections.abc import Callable
from dataclasses import dataclass, field

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import affected_tests  # noqa: E402
import test_results  # noqa: E402

MANIFEST = "tools/ci/test-tiers.json"
SOLUTION = affected_tests.SOLUTION
ARCHITECTURE_TESTS = "essentials/tests/Architecture/Tests/Elsa.Architecture.Tests.csproj"
WORK_DIR = "artifacts/local-tests"
HANG_TIMEOUT = "10m"  # run_shard.py's value: one test that makes no progress
DEFAULT_PROJECT_MINUTES = 15
LIST_TIMEOUT_SECONDS = 300
# Nothing that holds the one build slot may hold it for ever.
RESTORE_TIMEOUT_SECONDS = 20 * 60
BUILD_TIMEOUT_SECONDS = 60 * 60
HEARTBEAT_SECONDS = 20
STALE_SECONDS = 120
POLL_SECONDS = 5
NU1004 = re.compile(r"^\s*(?:\d+>)?(.+?\.csproj)\s*:\s*error NU1004", re.MULTILINE)
TRX_NS = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}

Run = Callable[..., subprocess.CompletedProcess]


class Refused(Exception):
    """The run cannot start; the message says what to do. Exit code 2."""


# Git ---------------------------------------------------------------------------------------------------------------

def _git(*arguments: str, check: bool = True) -> subprocess.CompletedProcess:
    return subprocess.run(["git", *arguments], capture_output=True, text=True, encoding="utf-8", errors="replace",
                          check=check)


def _commit(ref: str, git: Run) -> str | None:
    result = git("rev-parse", "--verify", "--quiet", f"{ref}^{{commit}}", check=False)
    return result.stdout.strip() or None if result.returncode == 0 else None


def pr_base() -> str | None:
    """The base branch of this branch's open pull request, when gh can tell."""
    if not shutil.which("gh"):
        return None
    try:
        result = subprocess.run(["gh", "pr", "view", "--json", "baseRefName,state", "--jq",
                                 'select(.state == "OPEN") | .baseRefName'],
                                capture_output=True, text=True, check=False, timeout=30)
    except (OSError, subprocess.TimeoutExpired):
        return None
    return result.stdout.strip() or None if result.returncode == 0 else None


def resolve_base(explicit: str | None, git: Run = _git, find_pr_base: Callable[[], str | None] = pr_base,
                 fetch: bool = True) -> tuple[str, str]:
    """(base ref, merge base with HEAD). An explicit base is used as given; otherwise the open PR's base, else main."""
    if explicit:
        candidates = [explicit]
    else:
        branch = find_pr_base()
        candidates = ([f"origin/{branch}"] if branch else []) + ["origin/main"]
        if fetch:
            # Best effort: a stale remote ref still gives a valid, older merge base.
            git("fetch", "--quiet", "origin", *(ref.split("/", 1)[1] for ref in candidates), check=False)
    for ref in candidates:
        if _commit(ref, git) is None:
            continue
        merge_base = git("merge-base", "HEAD", ref, check=False)
        if merge_base.returncode == 0 and merge_base.stdout.strip():
            return ref, merge_base.stdout.strip()
        raise Refused(f"HEAD and `{ref}` share no history; pass --base <ref> with the branch this work will merge into.")
    raise Refused(f"No base to diff against: {', '.join(f'`{ref}`' for ref in candidates)} "
                  "does not resolve. Pass --base <ref> with the branch this work will merge into.")


def changed_paths(merge_base: str, git: Run = _git) -> list[str]:
    """Paths that differ between the merge base and the working tree, untracked files included."""
    tracked = git("diff", "--name-only", "--no-renames", "-z", merge_base).stdout
    untracked = git("ls-files", "--others", "--exclude-standard", "-z").stdout
    return sorted({path for path in (tracked + untracked).split("\0") if path})


# Selection ---------------------------------------------------------------------------------------------------------

@dataclass
class Selection:
    everything: bool
    reason: str
    run: list[dict] = field(default_factory=list)       # {project, tier, suite, env}
    skipped: list[dict] = field(default_factory=list)   # {project, tier, why}
    untiered: list[str] = field(default_factory=list)   # affected test projects the manifest does not name


def select(decision: affected_tests.Decision, manifest: dict, tier: str, containers: bool,
           solution: set[str] | None = None) -> Selection:
    """Split the affected test projects by tier. `tier` is "pr" or "full"; `containers` says a runtime is reachable.
    `solution` holds the server solution's projects: only those must be in the manifest (Studio has its own solution)."""
    selection = Selection(decision.everything, decision.reason)
    suites: dict[str, list[dict]] = {}
    for suite in manifest.get("containerSuites", []):
        suites.setdefault(suite["project"], []).append(suite)
    secrets = manifest.get("secretsCompositionSuite") or {}
    named = set()
    for entry in manifest["projects"]:
        project = entry["project"]
        named.add(project)
        if not decision.keeps(project):
            continue
        if entry["tier"] == "pr":
            selection.run.append({"project": project, "tier": "pr", "suite": "", "env": {}})
        elif project == secrets.get("project"):
            selection.skipped.append({"project": project, "tier": entry["tier"],
                                      "why": "This PostgreSQL suite is skipped in both local tiers. "
                                             "Run the project directly with Docker or use full-tier CI."})
        elif tier != "full":
            selection.skipped.append({"project": project, "tier": entry["tier"], "why": "integration tier; run with --tier full"})
        elif project in suites and not containers:
            selection.skipped.append({"project": project, "tier": entry["tier"], "why": "container suite; no container runtime is reachable"})
        elif project in suites:
            for suite in suites[project]:
                selection.run.append({"project": project, "tier": entry["tier"], "suite": suite["suite"],
                                      "env": {suite["require"]: "1"} if suite.get("require") else {}})
        else:
            selection.run.append({"project": project, "tier": entry["tier"], "suite": "", "env": {}})
    if not decision.everything:
        selection.untiered = sorted(project for project in decision.affected
                                    if "/tests/" in f"/{project}" and project.endswith("Tests.csproj") and project not in named
                                    and (solution is None or project in solution))
    return selection


def narrow(selection: Selection, only: list[str] | None) -> None:
    """Keep the runs whose name holds one of the `--only` texts; the rest move to the skipped list, so they stay visible."""
    if not only:
        return
    kept = []
    for run in selection.run:
        if any(text.lower() in _name(run).lower() for text in only):
            kept.append(run)
        else:
            selection.skipped.append({**run, "why": "left out by --only; affected, and not run here"})
    selection.run = kept


def filter_refusal(test_filter: str | None, only: list[str] | None, runs: list[dict] | None = None) -> str | None:
    """Why `--filter` cannot be used as given, or None. It needs --only, so it never runs against every affected
    project, and it applies to `dotnet test` only, so no Studio package may be left in `runs`."""
    if test_filter is None:
        return None
    if not test_filter.strip():
        return "--filter needs an expression, for example --filter \"FullyQualifiedName~MyTests\"."
    if not only:
        return ("--filter needs --only: name the test project(s) the filter is meant for, "
                "so it does not run against every affected project.")
    packages = [_name(run) for run in runs or [] if run.get("package")]
    if packages:
        return ("--filter applies to `dotnet test` only, and this run would also run Studio packages: "
                + ", ".join(packages) + ". Narrow --only to the .NET test projects.")
    return None


def project_minutes(manifest: dict, project: str) -> float:
    local = manifest.get("localRun") or {}
    return float((local.get("projectTimeouts") or {}).get(project, local.get("projectTimeoutMinutes", DEFAULT_PROJECT_MINUTES)))


def selection_markdown(base: str, merge_base: str, paths: list[str], selection: Selection) -> str:
    lines = [f"- Base: `{base}`, merge base `{merge_base[:10]}`; {len(paths)} changed path(s).",
             f"- Selection: {'everything: ' if selection.everything else ''}{selection.reason}."]
    if selection.everything:
        # Every project: the counts say it; the run's table lists them.
        lines.append(f"- To run: all {len(selection.run)} test project(s) of this tier; {len(selection.skipped)} skipped.")
    else:
        lines.append(f"- To run ({len(selection.run)}):" if selection.run else "- To run: no test project.")
        lines += [f"  - `{_name(run)}` ({run['tier']})" for run in selection.run]
        if selection.skipped:
            lines.append(f"- Skipped ({len(selection.skipped)}):")
            lines += [f"  - `{_name(skip)}`: {skip['why']}" for skip in selection.skipped]
    for project in selection.untiered:
        lines.append(f"- Not in `{MANIFEST}`, so not run: `{project}`. Add it to a tier.")
    return "\n".join(lines)


# Studio ------------------------------------------------------------------------------------------------------------

STUDIO_WORKSPACE = re.compile(r"studio/pnpm-workspace\.yaml", re.IGNORECASE)  # `Studio/` before the root restructure
# Files directly in studio/ that every workspace package builds or tests with.
STUDIO_SHARED_SUFFIXES = (".json", ".yaml", ".yml", ".ts", ".js", ".mjs", ".cjs")
VITEST_EMPTY_REASON = "Vitest found no test files"


def studio_packages(tree: affected_tests.Tree) -> dict[str, dict]:
    """The pnpm workspace packages, by directory: {"name", "test" (it has a test script), "uses" (workspace names)}."""
    workspace = next((path for path in tree.files if STUDIO_WORKSPACE.fullmatch(path)), None)
    if workspace is None:
        return {}
    root = workspace.split("/", 1)[0]
    globs, listing = [], False
    for line in tree.read(workspace).splitlines():
        if re.match(r"^\S", line):
            listing = line.strip() == "packages:"
        elif listing and (item := re.match(r"^\s+-\s+['\"]?([^'\"#]+?)['\"]?\s*(?:#.*)?$", line)):
            globs.append(affected_tests.posixpath.normpath(f"{root}/{item.group(1)}"))
    manifests = [path for path in tree.files if path.endswith("/package.json") and "/node_modules/" not in path]
    directories = {path.rsplit("/", 1)[0] for path in manifests}
    packages = {}
    members = sorted(directory for directory in directories
                     if any(_glob_match(directory, pattern) for pattern in globs))
    for directory, text in zip(members, (tree.read(f"{directory}/package.json") for directory in members)):
        try:
            manifest = json.loads(text)
        except ValueError:
            continue
        uses = {name for section in ("dependencies", "devDependencies", "peerDependencies")
                for name, version in (manifest.get(section) or {}).items() if str(version).startswith("workspace:")}
        packages[directory] = {"name": manifest.get("name") or directory, "uses": uses, "root": root,
                               "test": bool((manifest.get("scripts") or {}).get("test"))}
    return packages


def _glob_match(directory: str, pattern: str) -> bool:
    """pnpm's workspace globs: `*` is one path segment, `**` any number."""
    expression = "".join("(?:.*)" if part == "**" else "[^/]*" if part == "*" else re.escape(part)
                         for part in re.split(r"(\*\*|\*)", pattern))
    return re.fullmatch(expression, directory) is not None


def studio_selection(paths: list[str], packages: dict[str, dict]) -> tuple[list[str], str]:
    """The package directories whose vitest suites the paths reach, and why. Dependents follow `workspace:` versions."""
    changed, shared = set(), None
    root = next((package["root"] for package in packages.values()), "studio")
    for path in paths:
        owner = max((directory for directory in packages if path.startswith(directory + "/")), key=len, default=None)
        if owner:
            if not path.endswith(".md"):
                changed.add(owner)
        elif path.startswith(root + "/") and path.count("/") == 1 and path.endswith(STUDIO_SHARED_SUFFIXES):
            shared = shared or path
    if shared:
        return sorted(directory for directory, package in packages.items() if package["test"]), \
            f"`{shared}` is shared by every Studio package"
    names = {packages[directory]["name"] for directory in changed}
    grew = True
    while grew:
        grew = False
        for package in packages.values():
            if package["name"] not in names and package["uses"] & names:
                names.add(package["name"])
                grew = True
    selected = sorted(directory for directory, package in packages.items() if package["name"] in names and package["test"])
    return selected, "changed Studio packages and the packages that depend on them" if selected else ""


def package_manager() -> list[str] | None:
    """How to start pnpm here: on the path, or through corepack, which reads studio/package.json's packageManager."""
    for candidate in (["pnpm"], ["corepack", "pnpm"]):
        executable = shutil.which(candidate[0])
        if executable:
            return [executable, *candidate[1:]]
    return None


def vitest_counters(report: str) -> tuple[dict[str, int], list[str]]:
    """Counters and failed test names from a Vitest JSON report. An unreadable or malformed report supplies no results."""
    empty = {"files": 0, "total": 0, "executed": 0, "passed": 0, "failed": 0}
    try:
        with open(report, encoding="utf-8") as handle:
            data = json.load(handle)
    except (OSError, ValueError):
        return empty, []
    if not isinstance(data, dict):
        return empty, []
    counters = [data.get(key) for key in ("numTotalTests", "numPassedTests", "numFailedTests",
                                          "numPendingTests", "numTodoTests")]
    if any(type(count) is not int or count < 0 for count in counters):
        return empty, []
    total, passed, failed_count, pending, todo = counters
    if max(passed, failed_count, pending + todo) > total:
        return empty, []
    suites = data.get("testResults")
    if not isinstance(suites, list):
        return empty, []
    failed = []
    assertion_count = 0
    for suite in suites:
        if not isinstance(suite, dict) or suite.get("status") not in ("passed", "failed"):
            return empty, []
        assertions = suite.get("assertionResults")
        if not isinstance(assertions, list):
            return empty, []
        assertion_count += len(assertions)
        for test in assertions:
            if not isinstance(test, dict) or test.get("status") not in ("passed", "failed", "pending", "skipped", "todo"):
                return empty, []
            if test["status"] == "failed":
                full_name = test.get("fullName", "")
                if not isinstance(full_name, str):
                    return empty, []
                name = full_name or test.get("title", "?")
                if not isinstance(name, str):
                    return empty, []
                failed.append(name)
        # A file that fails to load has no assertion, only a failed suite.
        if suite["status"] == "failed" and not assertions:
            name = suite.get("name", "?")
            if not isinstance(name, str):
                return empty, []
            message = str(suite.get("message", ""))
            detail = message.splitlines()[0][:120] if message else "failed to run"
            failed.append(f"{os.path.basename(name)}: {detail}")
    if assertion_count != total:
        return empty, []
    return {"files": 1, "total": total, "executed": total - pending - todo, "passed": passed,
            "failed": max(failed_count, len(failed))}, failed


def vitest_found_no_files(report: str, last_line: str, exit_code: int, timed_out: bool) -> bool:
    # Vitest 2 prints this when discovery finds no files and --passWithNoTests is set,
    # then exits without calling the JSON reporter. Require the report to be absent.
    return (not timed_out and exit_code == 0 and last_line == "No test files found, exiting with code 0"
            and not os.path.lexists(report))


def _name(run: dict) -> str:
    if run.get("package"):
        return run["package"]
    name = os.path.basename(run["project"]).removesuffix(".csproj")
    return f"{name} [{run['suite']}]" if run.get("suite") else name


# Machine-wide slots ------------------------------------------------------------------------------------------------

def lock_dir() -> str:
    return os.environ.get("ELSA_LOCAL_TESTS_LOCK_DIR") or os.path.join(tempfile.gettempdir(), "elsa-local-tests")


def process_alive(pid: int) -> bool:
    if pid <= 0:
        return False
    if sys.platform == "win32":
        import ctypes
        kernel32 = ctypes.windll.kernel32
        handle = kernel32.OpenProcess(0x1000, False, pid)  # PROCESS_QUERY_LIMITED_INFORMATION
        if not handle:
            return ctypes.GetLastError() == 5  # access denied: it exists, under another account
        try:
            code = ctypes.c_ulong()
            return bool(kernel32.GetExitCodeProcess(handle, ctypes.byref(code))) and code.value == 259  # STILL_ACTIVE
        finally:
            kernel32.CloseHandle(handle)
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return False
    except PermissionError:
        return True
    return True


class Slot:
    """One of `limit` machine-wide leases of a kind ("build", "test"): a lock file its holder keeps touching.

    A lease is stale when its runner is gone or has not touched it for STALE_SECONDS, unless the build or test it
    recorded is still running; that exception ends BUILD_TIMEOUT_SECONDS after the last touch, so a reused process id
    cannot hold a slot for ever. The next taker moves a stale lease aside and looks at it again before removing it.
    Two takers can still both replace one stale lease; each then checks that the file it created carries its token.
    """

    def __init__(self, kind: str, limit: int, directory: str | None = None, worktree: str | None = None,
                 log: Callable[[str], None] = print):
        self.kind, self.limit = kind, max(1, limit)
        self.directory = directory or lock_dir()
        self.worktree = worktree or os.getcwd()
        self.log = log
        self.token = uuid.uuid4().hex
        self.path: str | None = None
        self._stop = threading.Event()
        self._beat: threading.Thread | None = None
        self.child = 0

    def _write(self) -> None:
        with open(self.path, "w", encoding="utf-8") as handle:
            json.dump({"pid": os.getpid(), "child": self.child, "token": self.token, "worktree": self.worktree,
                       "started": self.started}, handle)

    def track(self, pid: int) -> None:
        """Record the build or test process this lease runs. While that process lives the lease is not stale, even
        when its runner was killed: the machine is still busy with it."""
        self.child = pid
        if self.path and (self._read(self.path) or {}).get("token") == self.token:  # never write over another's lease
            try:
                self._write()
            except OSError:
                pass

    def _read(self, path: str) -> dict | None:
        try:
            with open(path, encoding="utf-8") as handle:
                return json.load(handle)
        except (OSError, ValueError):
            return None

    def _stale(self, path: str) -> bool:
        try:
            age = time.time() - os.path.getmtime(path)
        except OSError:
            return False  # gone already; the next create decides
        holder = self._read(path)
        if holder is None:
            return age > 5  # empty or half-written: give its creator a moment
        if age <= BUILD_TIMEOUT_SECONDS and process_alive(int(holder.get("child") or 0)):
            return False  # its runner may be gone, but the build or test it started still occupies the machine
        return age > STALE_SECONDS or not process_alive(int(holder.get("pid", 0)))

    def _reclaim(self, path: str) -> None:
        """Remove a stale lease. The file is moved aside first and judged again there: when another taker replaced the
        stale lease with its own in the meantime, the moved file is a live lease and is put back."""
        aside = f"{path}.{self.token}"
        try:
            os.rename(path, aside)
        except OSError:
            return
        if not self._stale(aside):
            try:
                os.rename(aside, path)
                return
            except OSError:
                pass  # a third taker created the path meanwhile; the moved holder finds its token gone
        try:
            os.remove(aside)
        except OSError:
            pass

    def try_acquire(self) -> bool:
        os.makedirs(self.directory, exist_ok=True)
        for index in range(self.limit):
            path = os.path.join(self.directory, f"{self.kind}-{index}.lock")
            if os.path.exists(path) and self._stale(path):
                self._reclaim(path)
            try:
                descriptor = os.open(path, os.O_CREAT | os.O_EXCL | os.O_WRONLY)
            except FileExistsError:
                continue
            except OSError:
                continue  # Windows reports a file pending deletion as access denied
            self.started, self.child = time.strftime("%H:%M:%S"), 0
            with os.fdopen(descriptor, "w", encoding="utf-8") as handle:
                json.dump({"pid": os.getpid(), "child": 0, "token": self.token, "worktree": self.worktree,
                           "started": self.started}, handle)
            time.sleep(0.3)
            if (self._read(path) or {}).get("token") != self.token:
                continue  # another taker removed this file as stale and created its own
            self.path = path
            self._stop.clear()
            self._beat = threading.Thread(target=self._heartbeat, daemon=True)
            self._beat.start()
            return True
        return False

    def holders(self) -> list[dict]:
        found = []
        for index in range(self.limit):
            holder = self._read(os.path.join(self.directory, f"{self.kind}-{index}.lock"))
            if holder:
                found.append(holder)
        return found

    def acquire(self) -> None:
        waited, told = 0.0, ""
        while not self.try_acquire():
            holders = "; ".join(f"{h.get('worktree')} (pid {h.get('pid')}, since {h.get('started')})" for h in self.holders())
            if holders != told or waited % 60 < POLL_SECONDS:
                self.log(f"Waiting for a {self.kind} slot ({self.limit} on this machine). Held by: {holders or 'unknown'}")
                told = holders
            time.sleep(POLL_SECONDS)
            waited += POLL_SECONDS

    def _heartbeat(self) -> None:
        while not self._stop.wait(HEARTBEAT_SECONDS):
            try:
                os.utime(self.path)
            except OSError:
                continue  # moved aside for a moment by a taker judging it; the next beat touches it again

    def release(self) -> None:
        self._stop.set()
        if self.path and (self._read(self.path) or {}).get("token") == self.token:
            for _ in range(10):  # Windows refuses while a waiter has the file open to read it
                try:
                    os.remove(self.path)
                    break
                except FileNotFoundError:
                    break
                except OSError:
                    time.sleep(0.2)
        self.path = None

    def __enter__(self) -> "Slot":
        self.acquire()
        return self

    def __exit__(self, *_: object) -> None:
        self.release()


def _int_env(name: str, default: int) -> int:
    try:
        return max(1, int(os.environ.get(name, "")))
    except ValueError:
        return default


# Restore, build ----------------------------------------------------------------------------------------------------

def solution_filter(projects: list[str], solution_projects: set[str]) -> tuple[dict, list[str]]:
    """The filter over the selected projects the solution holds, and the selected projects it does not hold."""
    inside = sorted(project for project in set(projects) if project in solution_projects)
    outside = sorted(project for project in set(projects) if project not in solution_projects)
    relative = os.path.relpath(SOLUTION, WORK_DIR).replace("\\", "/")
    return {"solution": {"path": relative, "projects": inside}}, outside


def stale_lock_projects(output: str, root: str) -> list[str]:
    """Repository-relative projects whose locked-mode restore failed with NU1004."""
    found = set()
    for match in NU1004.finditer(output):
        path = match.group(1).strip()
        found.add(os.path.relpath(path, root).replace("\\", "/") if os.path.isabs(path) else path.replace("\\", "/"))
    return sorted(found)


def _logged(command: list[str], log_path: str, env: dict | None = None, timeout: float | None = None,
            cwd: str | None = None, slot: "Slot | None" = None) -> tuple[int, str, bool]:
    """Run a command with its output in a log file. Returns (exit code, output, timed out); a timeout kills the tree.
    The slot the command runs under records its process, so the lease outlives a killed runner while the command runs."""
    print("+ " + (f"(in {cwd}) " if cwd else "") + " ".join(command), flush=True)
    os.makedirs(os.path.dirname(log_path), exist_ok=True)
    options = {"creationflags": subprocess.CREATE_NEW_PROCESS_GROUP} if sys.platform == "win32" else {"start_new_session": True}
    timed_out = False
    with open(log_path, "w", encoding="utf-8", errors="replace") as log:
        process = subprocess.Popen(command, stdout=log, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL,
                                   env={**os.environ, **(env or {})}, cwd=cwd, **options)
        if slot:
            slot.track(process.pid)
        deadline = time.time() + timeout if timeout else None
        try:
            # Short waits, so Ctrl+C and SIGTERM are seen on Windows too, where one long wait is not interruptible.
            while True:
                try:
                    process.wait(timeout=1)
                    break
                except subprocess.TimeoutExpired:
                    if deadline and time.time() >= deadline:
                        timed_out = True
                        kill_tree(process)
                        break
        except KeyboardInterrupt:
            kill_tree(process)
            raise
        finally:
            if slot:
                slot.track(0)
    with open(log_path, encoding="utf-8", errors="replace") as log:
        return process.returncode if process.returncode is not None else 1, log.read(), timed_out


def kill_tree(process: subprocess.Popen) -> None:
    if sys.platform == "win32":
        subprocess.run(["taskkill", "/F", "/T", "/PID", str(process.pid)], capture_output=True, check=False)
    else:
        try:
            os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
    try:
        process.wait(timeout=30)
    except subprocess.TimeoutExpired:
        pass


def restore_command(target: str) -> list[str]:
    return ["dotnet", "restore", target, "--locked-mode", "-p:WarningsNotAsErrors=NU1603", "-nologo"]


def architecture_restore_commands(projects: list[str], update_locks: bool, all_projects: bool) -> list[list[str]]:
    """EfCoreDependencyGuardTests needs both graphs regardless of the requested build configuration."""
    if ARCHITECTURE_TESTS not in projects or (update_locks and not all_projects):
        return []
    # Match tools/architecture/restore-ci-project-graph.sh without requiring Bash on Windows.
    return [[*restore_command(SOLUTION), "-p:Configuration=Release"],
            [*restore_command(SOLUTION), "-p:Configuration=Debug", "-p:BaseIntermediateOutputPath=obj/ef-guard/Debug/"]]


def lock_recovery_command(merge_base: str, architecture: bool, tier: str, only: list[str] | None) -> str:
    """Recheck the same locked graphs, including the selected projects outside the solution."""
    command = ["python" if sys.platform == "win32" else "python3", "tools/ci/local_tests.py", "--update-locks"]
    if architecture:
        command.append("--all")
    command.extend(["--base", merge_base])
    if tier == "full":
        command.extend(["--tier", tier])
    command.extend(f"--only={text}" for text in only or [])
    return shlex.join(command)


def build_command(target: str, configuration: str, workers: int) -> list[str]:
    return ["dotnet", "build", target, "--no-restore", "-c", configuration, f"-m:{workers}", "-nodeReuse:false",
            "-p:WarningsNotAsErrors=NU1603", "-clp:ErrorsOnly;Summary", "-nologo"]


def _filter_arguments(test_filter: str | None) -> list[str]:
    return ["--filter", test_filter] if test_filter else []


def list_command(project: str, configuration: str, test_filter: str | None = None) -> list[str]:
    """`--list-tests` takes the same `--filter`, so the listed count stays comparable with what the filtered run ran."""
    return ["dotnet", "test", project, "-c", configuration, "--no-build", "--list-tests",
            "-p:WarningsNotAsErrors=NU1603", "-nologo", *_filter_arguments(test_filter)]


def test_command(project: str, configuration: str, results: str, test_filter: str | None = None) -> list[str]:
    return ["dotnet", "test", project, "-c", configuration, "--no-build", "-p:WarningsNotAsErrors=NU1603", "-nologo",
            "--logger", "trx", "--logger", "console;verbosity=normal", "--results-directory", results,
            "--blame-hang-timeout", HANG_TIMEOUT, "--blame-hang-dump-type", "none", *_filter_arguments(test_filter)]


def _tail(text: str, lines: int = 30) -> str:
    return "\n".join(text.splitlines()[-lines:])


# Results -----------------------------------------------------------------------------------------------------------

def listed_count(output: str) -> int | None:
    """The number of tests `dotnet test --list-tests` printed, or None when it printed no list."""
    marker = re.search(r"^The following Tests are available:\s*$", output, re.MULTILINE)
    if marker is None:
        return None
    count = 0
    for line in output[marker.end():].splitlines():
        if line.startswith("    ") and line.strip():
            count += 1
        elif line.strip():
            break
    return count


def trx_counters(directory: str) -> dict[str, int]:
    """Sum of the Counters of every TRX under a directory: total, executed, passed, failed."""
    totals = {"files": 0, "total": 0, "executed": 0, "passed": 0, "failed": 0}
    for root, _, files in os.walk(directory):
        for name in files:
            if not name.endswith(".trx"):
                continue
            try:
                counters = ET.parse(os.path.join(root, name)).getroot().find("t:ResultSummary/t:Counters", TRX_NS)
            except ET.ParseError:
                continue
            if counters is None:
                continue
            totals["files"] += 1
            for key in ("total", "executed", "passed", "failed"):
                totals[key] += int(counters.get(key, "0"))
    return totals


@dataclass
class Outcome:
    run: dict
    passed: bool
    executed: int = 0
    listed: int | None = None
    seconds: float = 0.0
    note: str = ""


def judge(run: dict, counters: dict[str, int], listed: int | None, failed: list[str], aborted: list[str],
          quarantine: set[str], timed_out: bool, minutes: float, seconds: float, last_line: str = "",
          exit_code: int = 0, filtered: bool = False) -> Outcome:
    """The verdict for one project run. Pure, so the self-test covers it. `listed` is compared with the TRX total,
    which counts skipped tests as `--list-tests` does. `exit_code` is passed for a vitest run only: `dotnet test`
    also exits non-zero for a quarantined failure, so there the TRX decides, as in CI. `filtered` marks a run under
    `--filter`: `dotnet test` passes such a run when the filter matches nothing, so here it fails instead."""
    notes = []
    real = [test for test in failed if test not in quarantine]
    quarantined = [test for test in failed if test in quarantine]
    passed = True
    if timed_out:
        passed = False
        notes.append(f"exceeded its {minutes:g}-minute cap and was stopped" + (f"; last output: {last_line}" if last_line else ""))
    if aborted:
        passed = False
        notes.append("aborted: " + "; ".join(aborted)[:300])
    if real:
        passed = False
        notes.append(f"{len(real)} failed: " + ", ".join(real[:5]) + (" ..." if len(real) > 5 else ""))
    if quarantined:
        notes.append(f"{len(quarantined)} quarantined failure(s) ignored")
    if not timed_out and counters["files"] == 0:
        passed = False
        notes.append("no test results were written")
    if listed is not None and counters["total"] < listed:
        passed = False
        notes.append(f"ran fewer tests ({counters['total']}) than it lists ({listed})")
    if filtered and not timed_out and counters["files"] and not counters["total"]:
        passed = False
        notes.append("--filter matched no test in this project")
    if not notes and counters["failed"] and not failed:
        passed = False
        notes.append(f"{counters['failed']} failed")
    if passed and exit_code:
        passed = False
        notes.append(f"the test command exited with code {exit_code}" + (f"; last output: {last_line}" if last_line else ""))
    if listed is None and not run.get("package") and not timed_out:
        notes.append("its tests could not be listed, so the count is unchecked")
    return Outcome(run, passed, counters["executed"], listed, seconds, "; ".join(notes))


def _duration(seconds: float) -> str:
    minutes, rest = divmod(int(round(seconds)), 60)
    return f"{minutes} m {rest:02d} s" if minutes else f"{rest} s"


def summary_markdown(base: str, merge_base: str, paths: list[str], selection: Selection, outcomes: list[Outcome],
                     build_seconds: float, total_seconds: float, test_filter: str | None = None) -> str:
    verdict = "passed" if outcomes and all(outcome.passed for outcome in outcomes) else "FAILED" if outcomes else "nothing to run"
    lines = [f"### Local affected tests: {verdict}", "",
             f"- Base: `{base}`, merge base `{merge_base[:10]}`; {len(paths)} changed path(s).",
             f"- Selection: {'everything: ' if selection.everything else ''}{selection.reason}.",
             f"- Build {_duration(build_seconds)}; total {_duration(total_seconds)}.", ""]
    if test_filter:
        lines[-1:-1] = [f"- Filter: `{test_filter}` (`dotnet test --filter`): only the matching tests ran, so these are not "
                        "whole-project results."]
    if outcomes:
        lines += ["| Test project | Tier | Outcome | Executed | Listed | Duration | Note |", "|---|---|---|---|---|---|---|"]
        for outcome in outcomes:
            listed = "?" if outcome.listed is None else str(outcome.listed)
            lines.append(f"| `{_name(outcome.run)}` | {outcome.run['tier']} | {'passed' if outcome.passed else '**failed**'} "
                         f"| {outcome.executed} | {listed} | {_duration(outcome.seconds)} | {outcome.note} |")
        lines.append("")
    skipped = selection.skipped
    if selection.everything:
        skipped = [skip for skip in skipped if skip["why"] == VITEST_EMPTY_REASON]
        other_skips = len(selection.skipped) - len(skipped)
        if other_skips:
            lines += [f"Skipped: {other_skips} test project(s) of the integration tier or without what they need here.", ""]
    if skipped:
        lines.append(f"Skipped ({len(skipped)}):")
        lines += [f"- `{_name(skip)}`: {skip['why']}" for skip in skipped]
        lines.append("")
    for project in selection.untiered:
        lines.append(f"Not in `{MANIFEST}`, so not run: `{project}`. Add it to a tier.")
    return "\n".join(lines).rstrip() + "\n"


# The run -----------------------------------------------------------------------------------------------------------

def container_runtime() -> bool:
    if not shutil.which("docker"):
        return False
    try:
        return subprocess.run(["docker", "info"], capture_output=True, check=False, timeout=20).returncode == 0
    except (OSError, subprocess.TimeoutExpired):
        return False


def _restore(commands: list[list[str]], out: str, root: str, slot: Slot) -> list[str]:
    """Locked-mode restore of every target. Returns the projects whose lock files are stale; raises on another failure."""
    stale: list[str] = []
    for index, command in enumerate(commands):
        log = os.path.join(out, f"restore-{index}.log")
        code, output, timed_out = _logged(command, log, timeout=RESTORE_TIMEOUT_SECONDS, slot=slot)
        if timed_out:
            raise RuntimeError(f"restore was stopped after {RESTORE_TIMEOUT_SECONDS // 60} minutes; see {log}")
        if code != 0:
            found = stale_lock_projects(output, root)
            if not found:
                print(_tail(output), flush=True)
                raise RuntimeError(f"restore failed; see {log}")
            stale += found
    return sorted(set(stale))


def update_locks(stale: list[str], out: str, slot: Slot) -> int:
    for index, project in enumerate(stale):
        code, output, _ = _logged(["dotnet", "restore", project, "--force-evaluate", "-p:WarningsNotAsErrors=NU1603", "-nologo"],
                                  os.path.join(out, f"update-locks-{index}.log"), timeout=RESTORE_TIMEOUT_SECONDS, slot=slot)
        if code != 0:
            print(_tail(output), flush=True)
            return 1
    changed = [path for path in changed_lock_files()]
    print("Lock files that now differ from HEAD:" if changed else "No lock file changed.")
    for path in changed:
        print(f"  {path}")
    return 0


def changed_lock_files(git: Run = _git) -> list[str]:
    output = git("status", "--porcelain", "-z", "--", "*packages.lock.json").stdout
    return sorted(entry[3:] for entry in output.split("\0") if entry)


def emit(summary: str, out: str | None, summary_path: str | None) -> None:
    """Print the summary and write it to the results directory, when there is one, and to --summary."""
    for path in ([os.path.join(out, "summary.md")] if out else []) + ([summary_path] if summary_path else []):
        with open(path, "w", encoding="utf-8") as handle:
            handle.write(summary)
    print("\n" + summary)
    if out:
        print(f"Results and logs: {out}")


def run(args: argparse.Namespace) -> int:
    started = time.time()
    refusal = filter_refusal(args.filter, args.only)
    if refusal:
        raise Refused(refusal)
    root = _git("rev-parse", "--show-toplevel").stdout.strip()
    # --out and --summary are the caller's paths; everything else is relative to the repository root.
    args.out = os.path.abspath(args.out) if args.out else None
    args.summary = os.path.abspath(args.summary) if args.summary else None
    os.chdir(root)
    base, merge_base = resolve_base(args.base, fetch=not args.no_fetch)
    paths = changed_paths(merge_base)
    with open(MANIFEST, encoding="utf-8") as handle:
        manifest = json.load(handle)
    if not paths:
        print(f"No change against `{base}` (merge base {merge_base[:10]}): nothing to run.")
        return 0
    graph = affected_tests.build_graph(affected_tests.Tree.worktree(include_untracked=True))
    decision = affected_tests.decide(paths, graph)
    selection = select(decision, manifest, args.tier, containers=args.tier == "full" and container_runtime(),
                       solution=graph.solution)
    packages = studio_packages(affected_tests.Tree.worktree(include_untracked=True))
    studio, studio_reason = studio_selection(paths, packages)
    studio_root = next((package["root"] for package in packages.values()), "studio")
    for directory in studio:
        selection.run.append({"project": directory, "tier": "studio", "suite": "", "env": {},
                              "package": packages[directory]["name"]})
    narrow(selection, args.only)
    refusal = filter_refusal(args.filter, args.only, selection.run)
    if refusal:
        raise Refused(refusal)
    print(selection_markdown(base, merge_base, paths, selection), flush=True)
    if args.filter:
        print(f"- Filter: `{args.filter}` (`dotnet test --filter`).", flush=True)
    if studio:
        print(f"- Studio: {studio_reason}.", flush=True)
    if args.select_only:
        return 0
    if selection.everything and not args.all and not args.update_locks:
        raise Refused("These changes select every test project. Pass --all to run them all here, "
                      "or leave the full run to CI (`gh workflow run ci.yml --ref <branch>`).")
    # The locked restore runs whenever a server project is affected, also when no test project is left to run here.
    restore_needed = decision.everything or bool(decision.affected & graph.solution)
    if not selection.run and not restore_needed:
        emit(summary_markdown(base, merge_base, paths, selection, [], 0, time.time() - started, args.filter), None, args.summary)
        return 1 if selection.untiered else 0

    out = args.out or os.path.join(WORK_DIR, time.strftime("%Y%m%dT%H%M%SZ", time.gmtime()))
    if os.path.isdir(out) and os.listdir(out):
        raise Refused(f"`{out}` is not empty; results of an earlier run would be counted again. Pass an empty --out.")
    os.makedirs(out, exist_ok=True)
    os.makedirs(WORK_DIR, exist_ok=True)
    projects = sorted({entry["project"] for entry in selection.run if not entry.get("package")})
    pnpm = package_manager() if any(entry.get("package") for entry in selection.run) else None
    studio_env = {"COREPACK_ENABLE_DOWNLOAD_PROMPT": "0", "CI": "1"}
    filter_json, outside = solution_filter(projects, graph.solution)
    targets = list(outside)
    filters = []
    if filter_json["solution"]["projects"]:
        filters.append(os.path.join(WORK_DIR, f"affected-{os.getpid()}.slnf"))
        with open(filters[-1], "w", encoding="utf-8") as handle:
            json.dump(filter_json, handle, indent=2)
        targets.insert(0, filters[-1])
    # The locked restore covers every affected project, also the ones this run leaves out (the integration tier,
    # --only): a stale lock file there would otherwise wait for CI.
    restore_commands = []
    architecture_restores = architecture_restore_commands(projects, args.update_locks, args.all)
    if architecture_restores:
        # Restore outside projects first so their dependencies cannot overwrite the guard's Release assets.
        restore_commands = [restore_command(project) for project in outside] + architecture_restores
    elif restore_needed or projects:
        if decision.everything:
            restore_commands = [restore_command(SOLUTION)]
        else:
            restore_json, _ = solution_filter(sorted(decision.affected | set(projects)), graph.solution)
            if restore_json["solution"]["projects"]:
                filters.append(os.path.join(WORK_DIR, f"restore-{os.getpid()}.slnf"))
                with open(filters[-1], "w", encoding="utf-8") as handle:
                    json.dump(restore_json, handle, indent=2)
                restore_commands = [restore_command(filters[-1])]
        restore_commands.extend(restore_command(project) for project in outside)

    workers = _int_env("ELSA_LOCAL_TESTS_BUILD_WORKERS", max(1, (os.cpu_count() or 2) // 2))
    build_started = time.time()
    try:
        with Slot("build", _int_env("ELSA_LOCAL_TESTS_BUILD_SLOTS", 1), worktree=root) as build_slot:
            build_started = time.time()
            stale = _restore(restore_commands, out, root, build_slot)
            if args.update_locks:
                if not stale:
                    print("No stale lock files found in the checked projects.")
                    return 0
                return update_locks(stale, out, build_slot)
            if stale:
                recovery = lock_recovery_command(merge_base, bool(architecture_restores), args.tier, args.only)
                raise Refused("These projects' packages.lock.json no longer match their references:\n"
                              + "\n".join(f"  {project}" for project in stale)
                              + "\nRecheck the same projects and regenerate only stale locks with:\n  " + recovery
                              + "\nThen commit the lock files that changed and run this command again.")
            for index, target in enumerate(targets):
                code, output, timed_out = _logged(build_command(target, args.configuration, workers),
                                                  os.path.join(out, f"build-{index}.log"), timeout=BUILD_TIMEOUT_SECONDS,
                                                  slot=build_slot)
                if code != 0 or timed_out:
                    print(_tail(output, 60), flush=True)
                    print(f"\nBuild {'was stopped after ' + str(BUILD_TIMEOUT_SECONDS // 60) + ' minutes' if timed_out else 'failed'}; "
                          f"no test ran. Log: {os.path.join(out, f'build-{index}.log')}")
                    return 1
            if pnpm:
                # Studio's locked restore: the lock file decides, and is never rewritten. It starts in the Studio root,
                # because corepack picks the pnpm version from the packageManager of the directory it starts in.
                code, output, timed_out = _logged([*pnpm, "install", "--frozen-lockfile", "--prefer-offline"],
                                                  os.path.join(out, "pnpm-install.log"), studio_env,
                                                  RESTORE_TIMEOUT_SECONDS, cwd=studio_root, slot=build_slot)
                if code != 0 or timed_out:
                    print(_tail(output, 40), flush=True)
                    print(f"\n`pnpm install --frozen-lockfile` failed in {studio_root}/; no test ran. "
                          f"Log: {os.path.join(out, 'pnpm-install.log')}")
                    return 1
    finally:
        for path in filters:
            if os.path.exists(path):
                os.remove(path)
    build_seconds = time.time() - build_started
    if not selection.run:
        emit(summary_markdown(base, merge_base, paths, selection, [], build_seconds, time.time() - started, args.filter), out, args.summary)
        return 1 if selection.untiered else 0

    quarantine = {entry["test"] for entry in manifest.get("quarantine", [])}
    outcomes = []
    test_slots = _int_env("ELSA_LOCAL_TESTS_TEST_SLOTS", 2)
    for index, entry in enumerate(selection.run):
        results = os.path.join(out, str(index))
        minutes = project_minutes(manifest, entry["project"])
        if entry.get("package"):
            report = os.path.abspath(os.path.join(results, "vitest.json"))
            if pnpm is None:
                outcome = Outcome(entry, False, note="pnpm is not installed and corepack is not on the path; "
                                                     "install Node.js with corepack, then run this again")
            else:
                with Slot("test", test_slots, worktree=root) as test_slot:
                    test_started = time.time()
                    code, output, timed_out = _logged(
                        [*pnpm, "--filter", entry["package"], "test", "--no-color", "--reporter=default",
                         "--reporter=json", f"--outputFile.json={report}"],
                        os.path.join(results, "test.log"), studio_env, minutes * 60, cwd=studio_root, slot=test_slot)
                    seconds = time.time() - test_started
                last_line = next((line.strip() for line in reversed(output.splitlines()) if line.strip()), "")[:160]
                if vitest_found_no_files(report, last_line, code, timed_out):
                    selection.skipped.append({**entry, "why": VITEST_EMPTY_REASON})
                    print(f"  skipped: {_name(entry)}; {VITEST_EMPTY_REASON}", flush=True)
                    continue
                counters, failed = vitest_counters(report)
                outcome = judge(entry, counters, None, failed, [], set(), timed_out, minutes, seconds, last_line,
                                exit_code=0 if timed_out else code)
            print(f"  {'passed' if outcome.passed else 'FAILED'}: {_name(entry)}, {outcome.executed} executed, "
                  f"{_duration(outcome.seconds)}{'; ' + outcome.note if outcome.note else ''}", flush=True)
            outcomes.append(outcome)
            continue
        with Slot("test", test_slots, worktree=root) as test_slot:
            test_started = time.time()
            _, listing, _ = _logged(list_command(entry["project"], args.configuration, args.filter),
                                    os.path.join(results, "list.log"), entry["env"], LIST_TIMEOUT_SECONDS, slot=test_slot)
            _, output, timed_out = _logged(test_command(entry["project"], args.configuration, results, args.filter),
                                           os.path.join(results, "test.log"), entry["env"], minutes * 60, slot=test_slot)
            seconds = time.time() - test_started
        trx = test_results.read_trx(results)
        last_line = next((line.strip() for line in reversed(output.splitlines()) if line.strip()), "")[:160]
        outcome = judge(entry, trx_counters(results), listed_count(listing), trx.failed(), trx.aborted, quarantine,
                        timed_out, minutes, seconds, last_line, filtered=bool(args.filter))
        print(f"  {'passed' if outcome.passed else 'FAILED'}: {_name(entry)}, {outcome.executed} executed, "
              f"{_duration(seconds)}{'; ' + outcome.note if outcome.note else ''}", flush=True)
        outcomes.append(outcome)

    emit(summary_markdown(base, merge_base, paths, selection, outcomes, build_seconds, time.time() - started, args.filter), out, args.summary)
    if selection.untiered:
        print(f"Failed: {len(selection.untiered)} affected test project(s) are missing from {MANIFEST}; CI fails on that too.")
    return 0 if all(outcome.passed for outcome in outcomes) and not selection.untiered else 1


# Self-test ---------------------------------------------------------------------------------------------------------

def self_test() -> int:
    failures: list[str] = []

    def check(name: str, condition: bool) -> None:
        if not condition:
            failures.append(name)

    # Selection by tier.
    manifest = {"projects": [{"project": "tests/A/A.Tests.csproj", "tier": "pr"},
                             {"project": "tests/B/B.Tests.csproj", "tier": "integration"},
                             {"project": "tests/C/C.ProviderTests.csproj", "tier": "integration"},
                             {"project": "tests/D/D.Tests.csproj", "tier": "pr"},
                             {"project": "tests/S/S.Tests.csproj", "tier": "integration"}],
                "containerSuites": [{"suite": "c-native", "project": "tests/C/C.ProviderTests.csproj", "require": "REQUIRE_C"},
                                    {"suite": "c-plain", "project": "tests/C/C.ProviderTests.csproj"}],
                "secretsCompositionSuite": {"suite": "secrets", "project": "tests/S/S.Tests.csproj"},
                "localRun": {"projectTimeoutMinutes": 15, "projectTimeouts": {"tests/B/B.Tests.csproj": 45}}}
    known = {entry["project"] for entry in manifest["projects"]} | {"tests/New/New.Tests.csproj", "tests/Shared/Shared.csproj"}
    affected = {"tests/A/A.Tests.csproj", "tests/B/B.Tests.csproj", "tests/C/C.ProviderTests.csproj", "tests/S/S.Tests.csproj",
                "tests/New/New.Tests.csproj", "tests/Shared/Shared.csproj", "src/A/A.csproj"}
    decision = affected_tests.Decision(False, "affected projects only", set(), affected, [], set(), known)
    integration = "integration tier; run with --tier full"
    for tier, containers, other_reasons in (
        ("pr", False, [integration, integration]),
        ("pr", True, [integration, integration]),
        ("full", False, ["container suite; no container runtime is reachable"]),
        ("full", True, []),
    ):
        reasons = {s["project"]: s["why"] for s in select(decision, manifest, tier, containers).skipped}
        why = reasons.pop(manifest["secretsCompositionSuite"]["project"], "")
        case = f"{tier}, containers={containers}"
        check(f"Secrets explains how to run outside the local runner ({case})",
              "both local tiers" in why and "PostgreSQL" in why and "directly with Docker" in why
              and "full-tier CI" in why and "--tier full" not in why)
        check(f"other integration suites keep their usual skip advice ({case})", list(reasons.values()) == other_reasons)
    chosen = select(decision, manifest, "pr", containers=False)
    check("pr tier runs only the affected PR-tier project", [r["project"] for r in chosen.run] == ["tests/A/A.Tests.csproj"])
    check("pr tier names the integration projects it skips",
          [s["project"] for s in chosen.skipped] == ["tests/B/B.Tests.csproj", "tests/C/C.ProviderTests.csproj", "tests/S/S.Tests.csproj"])
    check("an affected test project the manifest does not name is reported", chosen.untiered == ["tests/New/New.Tests.csproj"])
    chosen = select(decision, manifest, "full", containers=False)
    check("full tier without a container runtime skips the container suite",
          [r["project"] for r in chosen.run] == ["tests/A/A.Tests.csproj", "tests/B/B.Tests.csproj"]
          and {s["project"] for s in chosen.skipped} == {"tests/C/C.ProviderTests.csproj", "tests/S/S.Tests.csproj"})
    chosen = select(decision, manifest, "full", containers=True)
    suites = [(r["suite"], r["env"]) for r in chosen.run if r["project"] == "tests/C/C.ProviderTests.csproj"]
    check("full tier with a runtime runs each suite with its own required-provider variable",
          suites == [("c-native", {"REQUIRE_C": "1"}), ("c-plain", {})])
    check("the Secrets composition suite stays with CI", [s["project"] for s in chosen.skipped] == ["tests/S/S.Tests.csproj"])
    everything = select(affected_tests.Decision(True, "`global.json` is a shared build input"), manifest, "pr", containers=False)
    check("everything keeps every PR-tier project", everything.everything and len(everything.run) == 2)
    nothing = select(affected_tests.Decision(False, "affected projects only", set(), set(), [], set(), known), manifest, "pr", False)
    check("documentation only selects nothing", not nothing.run and not nothing.skipped)
    check("a project timeout overrides the default", project_minutes(manifest, "tests/B/B.Tests.csproj") == 45
          and project_minutes(manifest, "tests/A/A.Tests.csproj") == 15 and project_minutes({}, "x") == DEFAULT_PROJECT_MINUTES)
    check("a test project outside the server solution needs no tier",
          select(decision, manifest, "pr", False, solution={"tests/A/A.Tests.csproj"}).untiered == [])
    narrowed = select(affected_tests.Decision(True, "everything"), manifest, "pr", containers=False)
    narrow(narrowed, ["d.tests"])
    check("--only keeps the matching runs and lists the others as affected and not run",
          [r["project"] for r in narrowed.run] == ["tests/D/D.Tests.csproj"]
          and any(s["project"] == "tests/A/A.Tests.csproj" and "--only" in s["why"] for s in narrowed.skipped))
    text = selection_markdown("origin/main", "0123456789abcdef", ["a", "b"], select(decision, manifest, "pr", False))
    check("the selection names what runs, what is skipped and why",
          "`A.Tests` (pr)" in text and "`B.Tests`: integration tier; run with --tier full" in text and "2 changed path(s)" in text)

    # Base resolution and changed paths, against a scripted git.
    def scripted(answers: dict[tuple, tuple[int, str]]) -> Run:
        def git(*arguments: str, check: bool = True) -> subprocess.CompletedProcess:
            code, out = answers.get(arguments, (1, ""))
            return subprocess.CompletedProcess(arguments, code, out, "")
        return git

    git = scripted({("rev-parse", "--verify", "--quiet", "origin/initiative/x^{commit}"): (0, "aaa\n"),
                    ("merge-base", "HEAD", "origin/initiative/x"): (0, "bbb\n"),
                    ("rev-parse", "--verify", "--quiet", "origin/main^{commit}"): (0, "ccc\n"),
                    ("merge-base", "HEAD", "origin/main"): (0, "ddd\n")})
    check("the open PR's base wins", resolve_base(None, git, lambda: "initiative/x", fetch=False) == ("origin/initiative/x", "bbb"))
    check("without a PR the base is main", resolve_base(None, git, lambda: None, fetch=False) == ("origin/main", "ddd"))
    check("an explicit base is used as given", resolve_base("origin/main", git, lambda: "initiative/x", fetch=False)[1] == "ddd")
    for label, arguments in (("an unknown explicit base", ("nope", git, lambda: None)),
                             ("no resolvable base", (None, scripted({}), lambda: None))):
        try:
            resolve_base(*arguments, fetch=False)
            check(f"{label} is refused", False)
        except Refused as refusal:
            check(f"{label} names --base", "--base" in str(refusal))
    git = scripted({("diff", "--name-only", "--no-renames", "-z", "bbb"): (0, "src/a b.cs\0 \0docs/x.md\0"),
                    ("ls-files", "--others", "--exclude-standard", "-z"): (0, "tests/New.cs\0src/a b.cs\0")})
    check("changed paths join the diff and untracked files, odd names included",
          changed_paths("bbb", git) == [" ", "docs/x.md", "src/a b.cs", "tests/New.cs"])

    # Slots.
    with tempfile.TemporaryDirectory() as directory:
        messages: list[str] = []
        first = Slot("build", 1, directory, "w-1", messages.append)
        second = Slot("build", 1, directory, "w-2", messages.append)
        check("the first taker gets the slot", first.try_acquire())
        check("a second taker does not", not second.try_acquire())
        check("the holder's worktree is readable", [h["worktree"] for h in second.holders()] == ["w-1"])
        first.release()
        check("a released slot can be taken", second.try_acquire())
        second.release()
        check("release removes the lock file", not os.listdir(directory))
        finished = subprocess.Popen([sys.executable, "-c", "pass"])
        finished.wait()
        with open(os.path.join(directory, "build-0.lock"), "w", encoding="utf-8") as handle:
            json.dump({"pid": finished.pid, "token": "dead", "worktree": "w-dead", "started": "00:00:00"}, handle)
        check("a slot whose holder is gone is reclaimed", first.try_acquire())
        first.release()
        with open(os.path.join(directory, "build-0.lock"), "w", encoding="utf-8") as handle:
            json.dump({"pid": os.getpid(), "token": "silent", "worktree": "w-silent", "started": "00:00:00"}, handle)
        check("a live holder's slot is respected", not first.try_acquire())
        old = time.time() - STALE_SECONDS - 10
        os.utime(os.path.join(directory, "build-0.lock"), (old, old))
        check("a slot not touched for too long is reclaimed", first.try_acquire())
        first.release()
        running = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)"])
        with open(os.path.join(directory, "build-0.lock"), "w", encoding="utf-8") as handle:
            json.dump({"pid": finished.pid, "child": running.pid, "token": "orphan", "worktree": "w-killed", "started": "00:00:00"}, handle)
        os.utime(os.path.join(directory, "build-0.lock"), (old, old))
        check("a slot whose runner died while its build still runs is not reclaimed", not first.try_acquire())
        running.kill()
        running.wait()
        check("once that build is gone the slot is reclaimed", first.try_acquire())
        first.track(os.getpid())
        check("a lease records the process it runs", second.holders()[0]["child"] == os.getpid())
        first.release()
        check("reclaiming leaves no file behind", not os.listdir(directory))
        running = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)"])
        with open(os.path.join(directory, "build-0.lock"), "w", encoding="utf-8") as handle:
            json.dump({"pid": finished.pid, "child": running.pid, "token": "reused", "worktree": "w-old", "started": "00:00:00"}, handle)
        ancient = time.time() - BUILD_TIMEOUT_SECONDS - 60
        os.utime(os.path.join(directory, "build-0.lock"), (ancient, ancient))
        check("a recorded process id that is alive long after the last touch does not hold the slot", first.try_acquire())
        running.kill()
        running.wait()
        intruder = Slot("build", 1, directory, "w-x", messages.append)
        intruder.path, intruder.started = first.path, "00:00:00"
        intruder.track(123)
        check("a lease is never written over by a slot that does not hold it", second.holders()[0]["token"] == first.token)
        intruder.path = None
        first._reclaim(first.path)
        check("a live lease moved aside by a taker is put back", second.holders() and second.holders()[0]["token"] == first.token)
        first.release()
        two = [Slot("test", 2, directory, f"w-{n}", messages.append) for n in range(3)]
        check("two test slots admit two takers and no third", two[0].try_acquire() and two[1].try_acquire() and not two[2].try_acquire())
        for slot in two:
            slot.release()
    check("this process is alive and a finished one is not", process_alive(os.getpid()) and not process_alive(finished.pid))

    # Restore and build.
    filter_json, outside = solution_filter(["tests/A/A.Tests.csproj", "prototypes/P/P.Tests.csproj", "tests/A/A.Tests.csproj"],
                                           {"tests/A/A.Tests.csproj", "src/A/A.csproj"})
    check("the filter holds the solution's projects once, relative to the work directory",
          filter_json == {"solution": {"path": "../../Elsa.Server.slnx", "projects": ["tests/A/A.Tests.csproj"]}})
    check("a project outside the solution is built by path", outside == ["prototypes/P/P.Tests.csproj"])
    root = os.path.abspath(os.sep + os.path.join("repo", "w"))
    absolute = os.path.join(root, "src", "A", "A.csproj")
    output = (f"  Determining projects to restore...\n{absolute} : error NU1004: The project reference B has changed. [{absolute}]\n"
              f"     3>src/C/C.csproj : error NU1004: The package reference X version has changed\n"
              f"{absolute} : error NU1004: again\nsrc/D/D.csproj : error NU1101: Unable to find package\n")
    check("stale lock files are read from NU1004 only", stale_lock_projects(output, root) == ["src/A/A.csproj", "src/C/C.csproj"])
    check("restore is locked", "--locked-mode" in restore_command("x.slnf"))

    analyzer = "essentials/tests/Architecture/Analyzers/Tests/Elsa.Architecture.Analyzers.Tests.csproj"
    guard = Selection(False, "affected", run=[{"project": path, "suite": ""} for path in (analyzer, ARCHITECTURE_TESTS)])
    projects = [r["project"] for r in guard.run]
    graphs = architecture_restore_commands(projects, update_locks=False, all_projects=False)
    check("Architecture restores Release and isolated Debug once each", graphs == [
        [*restore_command(SOLUTION), "-p:Configuration=Release"],
        [*restore_command(SOLUTION), "-p:Configuration=Debug", "-p:BaseIntermediateOutputPath=obj/ef-guard/Debug/"]])
    merge_base = "0123456789abcdef" * 2 + "01234567"
    recovery = shlex.split(lock_recovery_command(merge_base, bool(graphs), "pr", None))
    check("the Architecture repair rechecks the same graphs, including stale projects outside the affected set",
          recovery[1:] == ["tools/ci/local_tests.py", "--update-locks", "--all", "--base", merge_base]
          and architecture_restore_commands(projects, "--update-locks" in recovery, "--all" in recovery) == graphs)
    check("ordinary --update-locks stays scoped to affected projects",
          not architecture_restore_commands(projects, update_locks=True, all_projects=False))
    check("repair preserves tier and repeated --only for projects outside the solution",
          shlex.split(lock_recovery_command(merge_base, False, "full", ["Analyzers", "Other [native]"]))[2:] == [
              "--update-locks", "--base", merge_base, "--tier", "full", "--only=Analyzers", "--only=Other [native]"])
    narrow(guard, ["Analyzers"])
    for update in (False, True):
        check("Architecture narrowed out leaves the affected restore alone even with --all",
              not architecture_restore_commands([r["project"] for r in guard.run], update, all_projects=True))
        check("no tests need no guard restores", not architecture_restore_commands([], update, all_projects=True))

    command = build_command("x.slnf", "Debug", 6)
    check("build does not restore and caps its workers", "--no-restore" in command and "-m:6" in command)
    command = test_command("tests/A/A.Tests.csproj", "Debug", "out/0")
    check("tests do not build and carry the hang timeout",
          "--no-build" in command and command[command.index("--blame-hang-timeout") + 1] == HANG_TIMEOUT)
    dotnet_run = {"project": "tests/A/A.Tests.csproj", "tier": "pr", "suite": "", "env": {}}
    studio_run = {"project": "studio/packages/ui", "tier": "studio", "suite": "", "env": {}, "package": "@elsa/ui"}
    check("no --filter is never refused", filter_refusal(None, None, [studio_run]) is None)
    check("--filter without --only is refused", "needs --only" in (filter_refusal("Name=One", None) or ""))
    check("an empty --filter is refused", "needs an expression" in (filter_refusal(" ", ["A.Tests"]) or ""))
    check("--filter with --only and .NET runs only is accepted", filter_refusal("Name=One", ["A.Tests"], [dotnet_run]) is None)
    check("--filter with a Studio package left to run is refused and names it",
          "@elsa/ui" in (filter_refusal("Name=One", ["A"], [dotnet_run, studio_run]) or ""))
    check("without --filter neither command filters",
          "--filter" not in command and "--filter" not in list_command("tests/A/A.Tests.csproj", "Debug"))
    expression = "FullyQualifiedName~A.Tests.Two|Name=One"
    filtered_command = test_command("tests/A/A.Tests.csproj", "Debug", "out/0", expression)
    check("--filter reaches dotnet test as one argument, beside --no-build and the hang timeout",
          filtered_command[filtered_command.index("--filter") + 1] == expression and "--no-build" in filtered_command
          and filtered_command[filtered_command.index("--blame-hang-timeout") + 1] == HANG_TIMEOUT
          and filtered_command[:len(command)] == command)
    filtered_listing = list_command("tests/A/A.Tests.csproj", "Debug", expression)
    check("the listing takes the same --filter, so the listed count matches the filtered run",
          "--list-tests" in filtered_listing and "--no-build" in filtered_listing
          and filtered_listing[filtered_listing.index("--filter") + 1] == expression)

    # Results.
    listing = ("Test run for A.Tests.dll (.NETCoreApp,Version=v10.0)\nThe following Tests are available:\n"
               "    A.Tests.One\n    A.Tests.Two(value: 1)\n    A.Tests.Two(value: 2)\n\nDone.\n    not a test\n")
    check("listed tests are counted", listed_count(listing) == 3 and listed_count("No test is available") is None)
    with tempfile.TemporaryDirectory() as directory:
        os.makedirs(os.path.join(directory, "nested"))
        for name, counters in (("a.trx", 'total="5" executed="4" passed="3" failed="1"'),
                               (os.path.join("nested", "b.trx"), 'total="2" executed="2" passed="2" failed="0"')):
            with open(os.path.join(directory, name), "w", encoding="utf-8") as handle:
                handle.write(f'<TestRun xmlns="{TRX_NS["t"]}"><ResultSummary outcome="Completed"><Counters {counters} />'
                             "</ResultSummary></TestRun>")
        with open(os.path.join(directory, "broken.trx"), "w", encoding="utf-8") as handle:
            handle.write("<TestRun")
        check("TRX counters are summed", trx_counters(directory) == {"files": 2, "total": 7, "executed": 6, "passed": 5, "failed": 1})
    entry = {"project": "tests/A/A.Tests.csproj", "tier": "pr", "suite": "", "env": {}}
    good = {"files": 1, "total": 3, "executed": 3, "passed": 3, "failed": 0}
    check("a clean run passes", judge(entry, good, 3, [], [], set(), False, 15, 4).passed)
    check("more executed than listed passes (expanded theories)", judge(entry, {**good, "executed": 5}, 3, [], [], set(), False, 15, 4).passed)
    short = judge(entry, {**good, "total": 2, "executed": 2}, 3, [], [], set(), False, 15, 4)
    check("fewer run than listed fails and says so", not short.passed and "fewer tests (2) than it lists (3)" in short.note)
    check("a skipped test is listed and counted, so it does not fail the project",
          judge(entry, {**good, "executed": 2, "passed": 2}, 3, [], [], set(), False, 15, 4).passed)
    unlisted = judge(entry, good, None, [], [], set(), False, 15, 4)
    check("tests that could not be listed are said to be unchecked", unlisted.passed and "could not be listed" in unlisted.note)
    failed = judge(entry, {**good, "failed": 1}, 3, ["A.Tests.One"], [], set(), False, 15, 4)
    check("a failed test fails the project and is named", not failed.passed and "A.Tests.One" in failed.note)
    quarantined = judge(entry, {**good, "failed": 1}, 3, ["A.Tests.One"], [], {"A.Tests.One"}, False, 15, 4)
    check("a quarantined failure is reported and does not fail", quarantined.passed and "quarantined" in quarantined.note)
    capped = judge(entry, {"files": 0, "total": 0, "executed": 0, "passed": 0, "failed": 0}, 3, [], [], set(), True, 15, 900,
                   "Passed A.Tests.One [1 s]")
    check("a capped project fails with the cap and the last output",
          not capped.passed and "15-minute cap" in capped.note and "A.Tests.One" in capped.note)
    check("an aborted run fails with its reason",
          "hung" in judge(entry, good, 3, [], ["a.trx: the test host hung in A.Tests.Two"], set(), False, 15, 4).note)
    check("a run that wrote no results fails",
          not judge(entry, {"files": 0, "total": 0, "executed": 0, "passed": 0, "failed": 0}, None, [], [], set(), False, 15, 4).passed)
    empty = {"files": 1, "total": 0, "executed": 0, "passed": 0, "failed": 0}
    unmatched = judge(entry, empty, 0, [], [], set(), False, 15, 4, filtered=True)
    check("a --filter that matches no test fails the project and says so",
          not unmatched.passed and "--filter matched no test" in unmatched.note)
    check("a filtered run that ran its listed tests passes", judge(entry, good, 3, [], [], set(), False, 15, 4, filtered=True).passed)
    check("a filtered run that ran fewer tests than its filtered list fails",
          not judge(entry, {**good, "total": 2, "executed": 2}, 3, [], [], set(), False, 15, 4, filtered=True).passed)
    chosen = select(decision, manifest, "pr", containers=False)
    summary = summary_markdown("origin/main", "0123456789abcdef", ["a"], chosen, [judge(entry, good, 3, [], [], set(), False, 15, 64), short],
                               30, 100)
    check("the summary is a Markdown table with counts, the base and the skipped projects",
          "### Local affected tests: FAILED" in summary and "| `A.Tests` | pr | passed | 3 | 3 | 1 m 04 s |  |" in summary
          and "merge base `0123456789`" in summary and "`B.Tests`: integration tier" in summary
          and "Not in `tools/ci/test-tiers.json`" in summary)
    check("a filtered summary names the filter and says it is not whole-project evidence",
          "- Filter: `Name=One` (`dotnet test --filter`)" in summary_markdown("b", "m", [], chosen, [], 1, 2, "Name=One")
          and "Filter:" not in summary)
    check("a summary of all passing runs says passed",
          "passed" in summary_markdown("b", "m", [], chosen, [judge(entry, good, 3, [], [], set(), False, 15, 4)], 1, 2).splitlines()[0])

    # Studio.
    def package(name: str, *uses: str, test: bool = True) -> str:
        return json.dumps({"name": name, "scripts": {"test": "vitest run"} if test else {},
                           "dependencies": {use: "workspace:*" for use in uses} | {"react": "19.0.0"}})

    files = {
        "studio/pnpm-workspace.yaml": 'packages:\n  - "src/Hosting/Sdk"\n  - "src/Hosting/Ui"\n  - "src/Workflows/Client"\n'
                          '  - "../extensions/*/studio/*/Client"\n  - examples/host # trailing\noverrides:\n  - "not/a/package"\n',
        "studio/package.json": package("root"),
        "studio/src/Hosting/Sdk/package.json": package("@x/sdk", test=False),
        "studio/src/Hosting/Ui/package.json": package("@x/ui", "@x/sdk"),
        "studio/src/Workflows/Client/package.json": package("@x/workflows", "@x/ui"),
        "studio/src/Workflows/Client/src/a.test.ts": "",
        "studio/examples/host/package.json": package("@x/host", "@x/workflows"),
        "extensions/Decisions/studio/Decisions/Client/package.json": package("@x/decisions", "@x/sdk"),
        "extensions/Decisions/studio/Decisions/Client/node_modules/dep/package.json": package("dep"),
        "extensions/Decisions/src/Other/package.json": package("@x/not-a-member"),
        "studio/not/a/package/package.json": package("@x/override-line"),
    }
    tree = affected_tests.Tree(sorted(files), lambda wanted: {path: files.get(path, "") for path in wanted})
    members = studio_packages(tree)
    check("workspace members come from the packages list only, an extension's Client included",
          sorted(members) == ["extensions/Decisions/studio/Decisions/Client", "studio/examples/host", "studio/src/Hosting/Sdk",
                              "studio/src/Hosting/Ui", "studio/src/Workflows/Client"])
    check("a tree without the Studio workspace has no packages", studio_packages(affected_tests.Tree([], lambda wanted: {})) == {})
    picked, why = studio_selection(["studio/src/Hosting/Ui/src/button.tsx"], members)
    check("a changed package selects itself and its dependents",
          picked == ["studio/examples/host", "studio/src/Hosting/Ui", "studio/src/Workflows/Client"] and "depend" in why)
    picked, _ = studio_selection(["studio/src/Hosting/Sdk/src/api.ts"], members)
    check("a package without a test script is not run, its dependents are",
          picked == ["extensions/Decisions/studio/Decisions/Client", "studio/examples/host", "studio/src/Hosting/Ui", "studio/src/Workflows/Client"])
    check("an extension's Client package is selected by its own path",
          studio_selection(["extensions/Decisions/studio/Decisions/Client/src/x.ts"], members)[0] == ["extensions/Decisions/studio/Decisions/Client"])
    picked, why = studio_selection(["studio/tsconfig.base.json"], members)
    check("a shared Studio root file selects every package with tests", len(picked) == 4 and "tsconfig.base.json" in why)
    renamed = {("Studio" + path[6:] if path.startswith("studio/") else path): text for path, text in files.items()}
    capital = studio_packages(affected_tests.Tree(sorted(renamed), lambda wanted: {path: renamed.get(path, "") for path in wanted}))
    check("the Studio folder is found under either spelling",
          "Studio/src/Hosting/Ui" in capital and studio_selection(["Studio/tsconfig.base.json"], capital)[0]
          and studio_selection(["Studio/src/Hosting/Ui/a.ts"], capital)[0])
    for path in ("studio/README.md", "studio/src/Hosting/Ui/README.md", "studio/docs/guide.md", "studio/tests/browser/a.spec.ts",
                 "studio/src/Hosting/Elsa.Studio.Hosting.csproj", "essentials/src/A/A.cs"):
        check(f"no vitest suite for {path}", studio_selection([path], members) == ([], ""))
    studio_entry = {"project": "studio/src/Hosting/Ui", "tier": "studio", "suite": "", "env": {}, "package": "@x/ui"}
    with tempfile.TemporaryDirectory() as directory:
        report = os.path.join(directory, "vitest.json")
        with open(report, "w", encoding="utf-8") as handle:
            json.dump({"numTotalTests": 5, "numPassedTests": 3, "numFailedTests": 1, "numPendingTests": 1, "numTodoTests": 0, "testResults": [
                {"name": "/w/a.test.ts", "status": "failed", "assertionResults": [
                    {"fullName": "a works", "status": "passed"}, {"fullName": "a breaks", "status": "failed"},
                    {"fullName": "a waits", "status": "skipped"}, {"fullName": "a repeats", "status": "passed"},
                    {"fullName": "a finishes", "status": "passed"}]},
                {"name": "/w/b.test.ts", "status": "failed", "message": "SyntaxError: bad import\n at x", "assertionResults": []}]}, handle)
        counters, broken = vitest_counters(report)
        check("vitest counters and failures are read, a file that fails to load included",
              counters == {"files": 1, "total": 5, "executed": 4, "passed": 3, "failed": 2}
              and broken == ["a breaks", "b.test.ts: SyntaxError: bad import"])
        missing_report = os.path.join(directory, "none.json")
        empty_message = "No test files found, exiting with code 0"
        check("a missing Vitest report is only skipped after successful zero-file discovery",
              vitest_found_no_files(missing_report, empty_message, 0, False)
              and not vitest_found_no_files(missing_report, "Unhandled Rejection", 0, False)
              and not vitest_found_no_files(missing_report, empty_message, 1, False)
              and not vitest_found_no_files(missing_report, empty_message, 0, True))
        missing, _ = vitest_counters(missing_report)
        check("a Vitest process that exits without results still fails",
              not judge(studio_entry, missing, None, [], [], set(), False, 15, 3, exit_code=1).passed)
        check("a present Vitest report takes precedence over the empty-suite message",
              not vitest_found_no_files(report, empty_message, 0, False))
        for bad_json in ("{", "{}"):
            with open(report, "w", encoding="utf-8") as handle:
                handle.write(bad_json)
            malformed, _ = vitest_counters(report)
            check(f"malformed Vitest report {bad_json!r} fails even with the empty-suite message",
                  not vitest_found_no_files(report, empty_message, 0, False)
                  and not judge(studio_entry, malformed, None, [], [], set(), False, 15, 3).passed)
        report_fields = {"numTotalTests": 1, "numPassedTests": 1, "numFailedTests": 0,
                         "numPendingTests": 0, "numTodoTests": 0}
        valid_suite = {"name": "/w/a.test.ts", "status": "passed",
                       "assertionResults": [{"status": "passed", "fullName": "a works"}]}
        valid_report = {**report_fields, "testResults": [valid_suite]}
        invalid_reports = [
            (f"{key}={value!r}", {**valid_report, key: value})
            for key in report_fields for value in (True, "1", 0.5, -1)
        ]
        invalid_reports += [
            (f"{key} exceeds the total", {**valid_report, key: 2})
            for key in ("numPassedTests", "numFailedTests", "numPendingTests", "numTodoTests")
        ]
        invalid_reports += [
            ("combined pending and todo counts exceed the total", {**valid_report, "numPendingTests": 1, "numTodoTests": 1}),
            ("fractional total with no suite records", {**valid_report, "numTotalTests": 0.5, "testResults": []}),
            ("a claimed pass without assertion records",
             {**valid_report, "testResults": [{**valid_suite, "assertionResults": []}]}),
            ("a suite container that is not a list", {**valid_report, "testResults": {}}),
            ("a missing suite record", {**valid_report, "testResults": [{}]}),
            ("a suite entry that is not an object", {**valid_report, "testResults": [None]}),
            ("an assertion container that is not a list",
             {**valid_report, "testResults": [{**valid_suite, "assertionResults": {}}]}),
            ("an assertion entry that is not an object",
             {**valid_report, "testResults": [{**valid_suite, "assertionResults": [None]}]}),
            ("an assertion without a status",
             {**valid_report, "testResults": [{**valid_suite, "assertionResults": [{}]}]}),
            ("a failed assertion with a nonstring name",
             {**valid_report, "testResults": [{**valid_suite, "assertionResults": [{"status": "failed", "fullName": ["broken"]}]}]}),
            ("a failed assertion with a nonstring fallback title",
             {**valid_report, "testResults": [{**valid_suite, "assertionResults": [{"status": "failed", "title": ["broken"]}]}]}),
            ("a failed suite with a nonstring name",
             {**valid_report, "testResults": [{"status": "failed", "name": ["broken"], "assertionResults": []}]}),
        ]
        for label, payload in invalid_reports:
            with open(report, "w", encoding="utf-8") as handle:
                json.dump(payload, handle)
            malformed, failures_read = vitest_counters(report)
            check(f"Vitest rejects {label}", malformed["files"] == 0 and not failures_read)
        with open(report, "w", encoding="utf-8") as handle:
            json.dump({**report_fields, "numTotalTests": 0, "numPassedTests": 0, "testResults": [
                {**valid_suite, "status": "failed", "assertionResults": [], "message": 123}]}, handle)
        numeric_setup_error, details = vitest_counters(report)
        check("a numeric Vitest setup error is retained as a failed suite with no assertions",
              numeric_setup_error["files"] == 1 and numeric_setup_error["failed"] == 1 and details == ["a.test.ts: 123"])
    check("a Studio run is named by its package", _name(studio_entry) == "@x/ui")
    check("a Studio run with a failed test fails", not judge(studio_entry, counters, None, broken, [], set(), False, 15, 3).passed)
    clean = {"files": 1, "total": 4, "executed": 4, "passed": 4, "failed": 0}
    errored = judge(studio_entry, clean, None, [], [], set(), False, 15, 3, "Unhandled Rejection", exit_code=1)
    check("a vitest run that exits non-zero with every test passing fails",
          not errored.passed and "exited with code 1" in errored.note
          and judge(studio_entry, clean, None, [], [], set(), False, 15, 3).passed)

    text = selection_markdown("origin/main", "0123456789abcdef", ["global.json"], everything)
    check("an everything selection prints counts, not every project", "all 2 test project(s)" in text and "A.Tests" not in text)

    with tempfile.TemporaryDirectory() as directory:
        target = os.path.join(directory, "s.md")
        with open(os.devnull, "w", encoding="utf-8") as quiet:
            shown, sys.stdout = sys.stdout, quiet
            try:
                emit("### summary\n", directory, target)
                emit("### summary\n", None, None)
            finally:
                sys.stdout = shown
        check("the summary is written to the results directory and to --summary",
              all(open(path, encoding="utf-8").read() == "### summary\n" for path in (target, os.path.join(directory, "summary.md"))))

    for failure in failures:
        print(f"local_tests self-test: {failure}", file=sys.stderr)
    if failures:
        return 1
    print("local_tests self-test: all cases pass")
    return 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--self-test", action="store_true")
    parser.add_argument("--base", help="the branch this work merges into (default: the open PR's base, else origin/main)")
    parser.add_argument("--tier", choices=["pr", "full"], default="pr")
    parser.add_argument("--all", action="store_true", help="confirm a full run when the changes select everything; "
                        "with --update-locks, recheck both solution graphs when Architecture is selected")
    parser.add_argument("--only", action="append", metavar="TEXT",
                        help="run only the selected projects whose name contains TEXT (repeatable); the others are "
                             "listed as affected and not run")
    parser.add_argument("--filter", metavar="EXPRESSION",
                        help="pass EXPRESSION to `dotnet test --filter` for the projects --only keeps (needs --only), "
                             "for example \"FullyQualifiedName~MyTests\"")
    parser.add_argument("--select-only", action="store_true", help="print the selection and stop")
    parser.add_argument("--update-locks", action="store_true", help="regenerate the lock files a locked restore names as stale")
    parser.add_argument("--configuration", default="Debug")
    parser.add_argument("--no-fetch", action="store_true", help="do not fetch the default base before diffing")
    parser.add_argument("--summary", help="also write the Markdown summary to this file")
    parser.add_argument("--out", help=f"results directory (default {WORK_DIR}/<UTC timestamp>)")
    args = parser.parse_args()
    if args.self_test:
        return self_test()

    def interrupt(*_: object) -> None:
        raise KeyboardInterrupt

    signal.signal(signal.SIGTERM, interrupt)  # a harness that ends this run also ends its build or test
    try:
        return run(args)
    except KeyboardInterrupt:
        print("\nInterrupted: the running build or test was stopped and its slot released.", file=sys.stderr)
        return 130
    except Refused as refusal:
        print(f"\nNot run: {refusal}", file=sys.stderr)
        return 2
    except (RuntimeError, subprocess.CalledProcessError, OSError) as error:
        print(f"\nlocal_tests: {error}", file=sys.stderr)
        return 1


if __name__ == "__main__":
    sys.exit(main())
