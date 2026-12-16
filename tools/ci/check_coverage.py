#!/usr/bin/env python3
"""Coverage ratchet for WellSite AutoPilot CI. Dependency-free.

`measure` merges the Cobertura reports that every .NET job writes (one per job, from
different operating systems), reads the frontend summary, and fails when either line
rate falls below tools/ci/coverage-policy/baseline.json by more than its tolerance.

`guard-baseline` runs on pull requests and fails when a baseline value is lowered
without its `reason` changing, so coverage can only go down as a visible decision.
"""
from __future__ import annotations

import argparse
import glob
import json
from pathlib import Path, PurePosixPath
import subprocess
import sys
import xml.etree.ElementTree as ET

SUITES = ("dotnet", "web")


def repo_relative(filename: str, root: Path, cache: dict[str, str]) -> str:
    """Map an absolute source path from any runner (or a /_/ deterministic path) to a repo path."""
    if filename in cache:
        return cache[filename]
    parts = PurePosixPath(filename.replace("\\", "/")).parts
    resolved = filename.replace("\\", "/")
    for index in range(len(parts)):
        candidate = "/".join(parts[index:])
        if candidate and (root / candidate).is_file():
            resolved = candidate
            break
    cache[filename] = resolved
    return resolved


def merge_cobertura(paths: list[str], root: Path) -> tuple[int, int]:
    """Union of line hits across reports: a line counts once, covered if any report hit it."""
    lines: dict[tuple[str, int], bool] = {}
    cache: dict[str, str] = {}
    for path in paths:
        for cls in ET.parse(path).getroot().iter("class"):
            source = repo_relative(cls.get("filename") or "", root, cache)
            for line in cls.iter("line"):
                key = (source, int(line.get("number", "0")))
                hit = int(line.get("hits", "0")) > 0
                lines[key] = lines.get(key, False) or hit
    return sum(lines.values()), len(lines)


def web_line_rate(summary_path: str) -> tuple[int, int]:
    total = json.loads(Path(summary_path).read_text(encoding="utf-8"))["total"]["lines"]
    return int(total["covered"]), int(total["total"])


def rate(covered: int, total: int) -> float:
    return covered / total if total else 0.0


def compare(measured: dict[str, float], baseline: dict) -> list[str]:
    tolerance = float(baseline.get("tolerance", 0.0))
    errors = []
    for suite in SUITES:
        floor = float(baseline[suite]["lineRate"])
        if measured[suite] + tolerance < floor:
            errors.append(
                f"{suite} line coverage {measured[suite]:.2%} is below the baseline {floor:.2%} "
                f"(tolerance {tolerance:.2%}). Add tests for the code this change adds or touches.")
    return errors


def raise_hints(measured: dict[str, float], baseline: dict) -> list[str]:
    hints = []
    for suite in SUITES:
        floor = float(baseline[suite]["lineRate"])
        if measured[suite] >= floor + 0.005:
            hints.append(f"{suite} coverage rose to {measured[suite]:.4f}; raise its lineRate in the baseline to keep the gain.")
    return hints


def measure(args: argparse.Namespace) -> int:
    root = Path(__file__).resolve().parents[2]
    reports = sorted(glob.glob(args.dotnet))
    if not reports:
        print(f"No .NET coverage reports match {args.dotnet}.", file=sys.stderr)
        return 1
    dotnet = merge_cobertura(reports, root)
    web = web_line_rate(args.web)
    measured = {"dotnet": rate(*dotnet), "web": rate(*web)}
    baseline = json.loads(Path(args.baseline).read_text(encoding="utf-8"))
    errors = compare(measured, baseline)
    hints = raise_hints(measured, baseline)

    rows = [
        "| Suite | Lines covered | Line rate | Baseline |",
        "| --- | --- | --- | --- |",
        f"| .NET ({len(reports)} jobs merged) | {dotnet[0]} / {dotnet[1]} | {measured['dotnet']:.2%} | {float(baseline['dotnet']['lineRate']):.2%} |",
        f"| Frontend (interaction tests) | {web[0]} / {web[1]} | {measured['web']:.2%} | {float(baseline['web']['lineRate']):.2%} |",
    ]
    report = "\n".join(["## Coverage", "", *rows, "", *[f"- {line}" for line in errors + hints]])
    print(report)
    if args.summary:
        with open(args.summary, "a", encoding="utf-8") as summary:
            summary.write(report + "\n")
    for hint in hints:
        print(f"::notice title=Coverage rose::{hint}")
    for error in errors:
        print(f"::error title=Coverage dropped::{error}")
    return 1 if errors else 0


def lowered(base: dict, head: dict) -> list[str]:
    errors = []
    for suite in SUITES:
        before = float(base.get(suite, {}).get("lineRate", 0.0))
        after = float(head[suite]["lineRate"])
        if after < before and head.get("reason") == base.get("reason"):
            errors.append(
                f"The {suite} coverage baseline was lowered from {before} to {after}. "
                "Coverage only goes down as a recorded decision: update `reason` in the same change.")
    if float(head.get("tolerance", 0.0)) > float(base.get("tolerance", 0.0)) and head.get("reason") == base.get("reason"):
        errors.append("The coverage tolerance was widened; update `reason` in the same change.")
    return errors


def guard_baseline(args: argparse.Namespace) -> int:
    if not args.base_sha:
        print("No pull request base; baseline guard skipped.")
        return 0
    path = "tools/ci/coverage-policy/baseline.json"
    root = Path(__file__).resolve().parents[2]
    shown = subprocess.run(["git", "show", f"{args.base_sha}:{path}"], cwd=root,
                           capture_output=True, text=True, check=False)
    if shown.returncode != 0:
        print("The base has no coverage baseline yet; nothing to compare.")
        return 0
    errors = lowered(json.loads(shown.stdout), json.loads((root / path).read_text(encoding="utf-8")))
    for error in errors:
        print(error, file=sys.stderr)
    return 1 if errors else 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    m = commands.add_parser("measure")
    m.add_argument("--dotnet", required=True, help="Glob of Cobertura reports to merge.")
    m.add_argument("--web", required=True, help="Vitest json-summary file.")
    m.add_argument("--baseline", required=True)
    m.add_argument("--summary", help="File to append a Markdown summary to.")
    g = commands.add_parser("guard-baseline")
    g.add_argument("--base-sha", default="")
    args = parser.parse_args()
    return measure(args) if args.command == "measure" else guard_baseline(args)


if __name__ == "__main__":
    sys.exit(main())
