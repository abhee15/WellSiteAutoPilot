#!/usr/bin/env python3
"""Fails CI when a test or project would silently stop being built, run or measured.

Dependency-free. Rules, each with the drift it prevents:
1. Every .csproj is in a solution, so CI compiles it (live-only projects included).
2. Every test project under tests/ is run by a step of ci.yml (`dotnet run --project tests/<name>`), or is
   declared live-only in tools/ci/test-inventory.json with a reason (and then no workflow may run it). A
   path filter or a path-filtered side workflow naming the project does not count: only ci.yml runs on
   every change and is measured.
3. Every `dotnet run` in ci.yml connects to the coverage session, so it is measured, and does so while
   its job's session is open (between `dotnet-coverage collect` and `dotnet-coverage shutdown`).
4. Every frontend test file is matched by a runner's glob.
5. Every Python test file sits in a directory that a workflow discovers.
6. The `CI passed` job needs every other job in ci.yml, so one required check covers all.
7. Every repo file a workflow names exists and is committed, so a .gitignore rule or a rename can't
   silently drop a CI policy or script.
"""
from __future__ import annotations

import fnmatch
import json
from pathlib import Path
import re
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[2]
SOLUTIONS = ("WellSiteAutoPilot.slnx", "dev/WellSiteAutoPilot.Dev.slnx")
PROJECT_ROOTS = ("src", "tests", "tools", "modules", "dev")
CI_WORKFLOW = ".github/workflows/ci.yml"
AGGREGATE_JOB = "ci-passed"


def read(root: Path, relative: str) -> str:
    return (root / relative).read_text(encoding="utf-8")


def workflows(root: Path) -> dict[str, str]:
    return {path.relative_to(root).as_posix(): path.read_text(encoding="utf-8")
            for path in sorted((root / ".github/workflows").glob("*.yml"))}


def projects(root: Path) -> list[str]:
    found = []
    for top in PROJECT_ROOTS:
        for path in (root / top).rglob("*.csproj"):
            relative = path.relative_to(root).as_posix()
            if not any(part in {"bin", "obj", "node_modules"} for part in path.parts):
                found.append(relative)
    return sorted(found)


def validate_solution_membership(root: Path) -> list[str]:
    listed: set[str] = set()
    for solution in SOLUTIONS:
        base = (root / solution).parent
        for match in re.finditer(r'Path="([^"]+\.csproj)"', read(root, solution)):
            listed.add((base / match.group(1)).resolve().relative_to(root.resolve()).as_posix())
    return [f"{project} is in no solution ({', '.join(SOLUTIONS)}), so CI never compiles it."
            for project in projects(root) if project not in listed]


def runs_test_project(text: str, name: str) -> bool:
    """A step that runs the project, not merely a mention (a path filter, a comment or a log name)."""
    pattern = rf"(?m)^(?!\s*#).*\bdotnet (?:run|test)\b.*--project\s+tests/{re.escape(name)}(?=[/\s\"']|$)"
    return re.search(pattern, text) is not None


def validate_test_projects(root: Path, inventory: dict, flows: dict[str, str]) -> list[str]:
    live_only = inventory.get("liveOnly", {})
    errors = []
    names = sorted(path.parent.name for path in (root / "tests").glob("*/*.csproj"))
    ci = flows[CI_WORKFLOW]
    for name in names:
        if name in live_only:
            if not str(live_only[name]).strip():
                errors.append(f"tests/{name} is live-only but gives no reason in test-inventory.json.")
            if any(runs_test_project(text, name) for text in flows.values()):
                errors.append(f"tests/{name} is declared live-only but a workflow runs it; remove the declaration.")
        elif not runs_test_project(ci, name):
            errors.append(f"tests/{name} is run by no step of {CI_WORKFLOW}, so it gates no merge and is not measured. "
                          "Add a measured CI step, or declare it live-only with a reason. "
                          "A path filter or a side workflow does not count.")
    for name in sorted(set(live_only) - set(names)):
        errors.append(f"test-inventory.json declares {name} live-only, but tests/{name} does not exist.")
    return errors


def validate_coverage_wiring(ci: str) -> list[str]:
    errors = []
    for number, line in enumerate(ci.splitlines(), start=1):
        if re.search(r"(^|[\s\"(])dotnet run\b", line) and "dotnet-coverage connect" not in line:
            if "Start-Process" in line or line.strip().startswith("#"):
                continue
            errors.append(f"{CI_WORKFLOW}:{number}: `dotnet run` must go through `dotnet-coverage connect --nologo wsa-ci` so it is measured.")
    return errors + validate_coverage_windows(ci)


def validate_coverage_windows(ci: str) -> list[str]:
    """A `connect` only works while its job's session is open: after `collect` starts it, before `shutdown`."""
    errors = []
    job, opened, closed = None, None, None
    for number, line in enumerate(ci.splitlines(), start=1):
        heading = re.match(r"^  ([A-Za-z0-9_-]+):\s*$", line)
        if heading:
            job, opened, closed = heading.group(1), None, None
            continue
        if line.strip().startswith("#"):
            continue
        if "dotnet-coverage collect" in line:
            opened = number
        elif "dotnet-coverage shutdown" in line:
            closed = number
        elif "dotnet-coverage connect" in line and (opened is None or closed is not None):
            where = "before its coverage session starts" if opened is None else "after its coverage session is collected"
            errors.append(f"{CI_WORKFLOW}:{number}: job `{job}` connects to coverage {where}, so the step would fail. "
                          "Keep every measured run between `dotnet-coverage collect` and `dotnet-coverage shutdown`.")
    return errors


def runner_globs(root: Path) -> list[str]:
    package = json.loads(read(root, "src/web/package.json"))
    globs = []
    for script in package.get("scripts", {}).values():
        if script.startswith("node --test"):
            globs += ["src/web/" + token for token in script.split() if ".test." in token]
    vitest = read(root, "src/web/vitest.config.ts")
    include = re.search(r"include:\s*\[([^\]]*)\]", vitest)
    if include:
        globs += ["src/web/" + item for item in re.findall(r"'([^']+)'", include.group(1))]
    return globs


def glob_matches(path: str, pattern: str) -> bool:
    if "**/" in pattern:
        prefix, suffix = pattern.split("**/", 1)
        return path.startswith(prefix) and fnmatch.fnmatch(path[len(prefix):].rsplit("/", 1)[-1], suffix)
    return fnmatch.fnmatch(path, pattern) and path.count("/") == pattern.count("/")


def validate_web_tests(root: Path) -> list[str]:
    globs = runner_globs(root)
    errors = []
    for path in sorted((root / "src/web").rglob("*.test.*")):
        if "node_modules" in path.parts:
            continue
        relative = path.relative_to(root).as_posix()
        if not any(glob_matches(relative, pattern) for pattern in globs):
            errors.append(f"{relative} matches no frontend test runner glob ({', '.join(globs)}), so it never runs.")
    return errors


def validate_python_tests(root: Path, flows: dict[str, str]) -> list[str]:
    discovered = set(re.findall(r"unittest discover -s ([^\s]+)", "\n".join(flows.values())))
    errors = []
    for path in sorted(root.rglob("test_*.py")):
        if any(part in {"node_modules", ".git"} for part in path.parts):
            continue
        directory = path.parent.relative_to(root).as_posix()
        if directory not in discovered:
            errors.append(f"{path.relative_to(root).as_posix()} is in no directory a workflow discovers (`unittest discover -s`).")
    return errors


WORKFLOW_FILE = re.compile(
    r"(?<![A-Za-z0-9_./-])((?:tools|tests|src|modules|dev)/[A-Za-z0-9_./-]+"
    r"\.(?:py|json|xml|ps1|sh|mjs|js|ts|toml|ya?ml|csproj|slnx|md|txt))\b")


def tracked_files(root: Path) -> set[str] | None:
    try:
        listing = subprocess.run(["git", "ls-files"], cwd=root, capture_output=True, text=True, check=True)
    except (OSError, subprocess.CalledProcessError):
        return None
    return set(listing.stdout.splitlines())


def validate_workflow_files(root: Path, flows: dict[str, str]) -> list[str]:
    """A file a workflow names must be committed; an ignored or missing one silently changes what CI does."""
    tracked = tracked_files(root)
    errors = []
    for name, text in sorted(flows.items()):
        for path in sorted(set(WORKFLOW_FILE.findall(text))):
            if not (root / path).is_file():
                errors.append(f"{name} names {path}, which does not exist.")
            elif tracked is not None and path not in tracked:
                errors.append(f"{name} names {path}, which git does not track (check .gitignore), so CI never sees it.")
    return errors


def ci_jobs(ci: str) -> list[str]:
    body = ci.split("\njobs:\n", 1)[1]
    return re.findall(r"(?m)^  ([A-Za-z0-9_-]+):\s*$", body)


def validate_aggregate(ci: str) -> list[str]:
    jobs = ci_jobs(ci)
    if AGGREGATE_JOB not in jobs:
        return [f"{CI_WORKFLOW} has no `{AGGREGATE_JOB}` job to require in branch protection."]
    block = ci.split(f"\n  {AGGREGATE_JOB}:\n", 1)[1]
    needs = re.search(r"needs:\n((?:\s+- [A-Za-z0-9_-]+\n)+)", block)
    listed = set(re.findall(r"- ([A-Za-z0-9_-]+)", needs.group(1))) if needs else set()
    return [f"`{AGGREGATE_JOB}` does not need `{job}`, so its failure would not block a merge."
            for job in jobs if job != AGGREGATE_JOB and job not in listed]


def check(root: Path) -> list[str]:
    inventory = json.loads(read(root, "tools/ci/test-inventory.json"))
    flows = workflows(root)
    ci = flows[CI_WORKFLOW]
    return (validate_solution_membership(root)
            + validate_test_projects(root, inventory, flows)
            + validate_coverage_wiring(ci)
            + validate_web_tests(root)
            + validate_python_tests(root, flows)
            + validate_workflow_files(root, flows)
            + validate_aggregate(ci))


def main() -> int:
    errors = check(ROOT)
    for error in errors:
        print(f"::error title=Test inventory::{error}")
    if not errors:
        print("Test inventory is complete: every project is built, every test is run and measured.")
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
