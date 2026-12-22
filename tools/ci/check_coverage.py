#!/usr/bin/env python3
"""Coverage ratchet for WellSite AutoPilot CI. Dependency-free.

`measure` merges the Cobertura reports that every .NET job writes (one per job, from
different operating systems) and fails when the line rate falls below
tools/ci/coverage-policy/baseline.json by more than its tolerance. The frontend floor is
Vitest's own `coverage.thresholds` in src/web/vitest.config.ts (`npm run test:coverage`).

`guard-baseline` runs on pull requests and fails when either floor is lowered without the
baseline's `reason` changing, so coverage can only go down as a visible decision.
"""
from __future__ import annotations

import argparse
import glob
import json
from pathlib import Path, PurePosixPath
import re
import subprocess
import sys
import xml.etree.ElementTree as ET

SUITES = ("dotnet",)
VITEST_CONFIG = "src/web/vitest.config.ts"
BASELINE = "tools/ci/coverage-policy/baseline.json"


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


def merge_cobertura(paths: list[str], root: Path) -> tuple[int, int, dict[str, tuple[int, int]]]:
    """Union of line hits across reports: a line counts once, covered if any report hit it.

    Also returns (covered, total) per assembly, from each report's `package` names.
    """
    lines: dict[tuple[str, int], bool] = {}
    owners: dict[tuple[str, int], str] = {}
    cache: dict[str, str] = {}
    for path in paths:
        for package in ET.parse(path).getroot().iter("package"):
            assembly = package.get("name") or "?"
            for cls in package.iter("class"):
                source = repo_relative(cls.get("filename") or "", root, cache)
                for line in cls.iter("line"):
                    key = (source, int(line.get("number", "0")))
                    hit = int(line.get("hits", "0")) > 0
                    lines[key] = lines.get(key, False) or hit
                    owners.setdefault(key, assembly)
    assemblies: dict[str, list[int]] = {}
    for key, hit in lines.items():
        counts = assemblies.setdefault(owners[key], [0, 0])
        counts[0] += hit
        counts[1] += 1
    per_assembly = {name: (covered, total) for name, (covered, total) in assemblies.items()}
    return sum(lines.values()), len(lines), per_assembly


def product_assemblies(root: Path) -> list[str]:
    """Every product assembly under src/: the code the .NET coverage figure is meant to describe."""
    return sorted(path.stem for path in (root / "src").rglob("*.csproj")
                  if not any(part in {"bin", "obj"} for part in path.parts))


def unmeasured(expected: list[str], measured: dict[str, tuple[int, int]], baseline: dict) -> list[str]:
    """A product assembly no CI run loads is invisible to the line rate, so it must be declared."""
    declared = baseline.get("unmeasured", {})
    errors = []
    for name in expected:
        if name in measured:
            if name in declared:
                errors.append(f"{name} is now measured; remove it from `unmeasured` in the baseline.")
        elif not str(declared.get(name, "")).strip():
            errors.append(f"{name} is loaded by no CI test, so its code is not in the coverage figure. "
                          "Add a test that exercises it, or list it under `unmeasured` with a reason.")
    for name in sorted(set(declared) - set(expected)):
        errors.append(f"The baseline lists {name} as unmeasured, but src/ has no such project.")
    return errors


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
    covered, total, per_assembly = merge_cobertura(reports, root)
    dotnet = (covered, total)
    measured = {"dotnet": rate(*dotnet)}
    baseline = json.loads(Path(args.baseline).read_text(encoding="utf-8"))
    errors = compare(measured, baseline) + unmeasured(product_assemblies(root), per_assembly, baseline)
    hints = raise_hints(measured, baseline)

    rows = [
        "| Suite | Lines covered | Line rate | Baseline |",
        "| --- | --- | --- | --- |",
        f"| .NET ({len(reports)} jobs merged) | {dotnet[0]} / {dotnet[1]} | {measured['dotnet']:.2%} | {float(baseline['dotnet']['lineRate']):.2%} |",
    ]
    assembly_rows = ["| Assembly | Lines covered | Line rate |", "| --- | --- | --- |"] + [
        f"| {name} | {c} / {t} | {rate(c, t):.2%} |"
        for name, (c, t) in sorted(per_assembly.items(), key=lambda item: rate(*item[1]))]
    report = "\n".join(["## Coverage", "", *rows, "", *[f"- {line}" for line in errors + hints],
                        "", "### .NET by assembly, lowest first", "", *assembly_rows])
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


def vitest_thresholds(config: str) -> dict[str, float]:
    found = re.search(r"thresholds:\s*\{([^}]*)\}", config)
    return {key: float(value) for key, value in re.findall(r"(\w+):\s*([\d.]+)", found.group(1))} if found else {}


def lowered_thresholds(base_config: str, head_config: str, reason_changed: bool) -> list[str]:
    if reason_changed:
        return []
    base, head = vitest_thresholds(base_config), vitest_thresholds(head_config)
    return [f"The frontend `{metric}` coverage threshold in {VITEST_CONFIG} was lowered from {before:g} to "
            f"{head.get(metric, 0.0):g}. Coverage only goes down as a recorded decision: update `reason` in {BASELINE}."
            for metric, before in sorted(base.items()) if head.get(metric, 0.0) < before]


def show(root: Path, sha: str, path: str) -> str | None:
    shown = subprocess.run(["git", "show", f"{sha}:{path}"], cwd=root, capture_output=True, text=True, check=False)
    return shown.stdout if shown.returncode == 0 else None


def guard_baseline(args: argparse.Namespace) -> int:
    if not args.base_sha:
        print("No pull request base; baseline guard skipped.")
        return 0
    root = Path(__file__).resolve().parents[2]
    head = json.loads((root / BASELINE).read_text(encoding="utf-8"))
    base_text = show(root, args.base_sha, BASELINE)
    base = json.loads(base_text) if base_text else None
    errors = lowered(base, head) if base else []
    base_config = show(root, args.base_sha, VITEST_CONFIG)
    if base_config is not None:
        reason_changed = base is None or base.get("reason") != head.get("reason")
        errors += lowered_thresholds(base_config, (root / VITEST_CONFIG).read_text(encoding="utf-8"), reason_changed)
    for error in errors:
        print(error, file=sys.stderr)
    if not errors:
        print("Coverage floors were not lowered.")
    return 1 if errors else 0


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="command", required=True)
    m = commands.add_parser("measure")
    m.add_argument("--dotnet", required=True, help="Glob of Cobertura reports to merge.")
    m.add_argument("--baseline", required=True)
    m.add_argument("--summary", help="File to append a Markdown summary to.")
    g = commands.add_parser("guard-baseline")
    g.add_argument("--base-sha", default="")
    args = parser.parse_args()
    return measure(args) if args.command == "measure" else guard_baseline(args)


if __name__ == "__main__":
    sys.exit(main())
