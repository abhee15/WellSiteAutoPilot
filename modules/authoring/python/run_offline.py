"""Run a module offline on a recorded context; this is not a package loader or a sandbox.

With no project, it runs the kit's Python starter. With --project, it runs the Python module of a project folder, such as one
downloaded from Authoring: the manifest's entry point (module:function) is loaded from the project's code folder, and the
project's own manifest is the reviewed policy. Outputs are admitted only after the same reviewed input policy the worker
applies succeeds, as the .NET offline runner does. A module that runs on the kit's rules runtime (its code folder carries
wsa_rules.py) reads the context's numbers exactly, as decimals, and its report writes them back exactly.
"""
from __future__ import annotations

from datetime import datetime, timedelta, timezone
from decimal import Decimal
import importlib
import json
from pathlib import Path
import re
import sys
from typing import Callable

MAXIMUM_FIXTURE_BYTES = 262144
PROJECT_MANIFEST = "module.manifest.json"
PROJECT_CODE_FOLDER = "code"
RULES_RUNTIME = "wsa_rules.py"
KIT_FOLDER = Path(__file__).resolve().parent
_ENTRY_POINT = re.compile(r"([A-Za-z_][A-Za-z0-9_]*(?:\.[A-Za-z_][A-Za-z0-9_]*)*):([A-Za-z_][A-Za-z0-9_]*)")
_DEFAULT_TIME = datetime(1, 1, 1, tzinfo=timezone.utc)


def _time(value: str) -> datetime:
    result = datetime.fromisoformat(value.replace("Z", "+00:00"))
    if result.utcoffset() != timedelta(0):
        raise ValueError("UTC timestamp required")
    return result


def _failed(code: str) -> dict:
    return {"outcomeCode": code, "failureCode": code, "engineeringResults": [], "recommendations": [],
            "controlIntents": [], "stateUpdates": {}, "alarmIntents": None, "actionGroups": None, "decisions": None,
            "rule": None}


def _same(left: str | None, right: str | None) -> bool:
    return left is not None and right is not None and left.upper() == right.upper()


def _policy(item: dict, requirement: dict, now: datetime) -> str | None:
    """The reviewed input policy of the worker (LogicModuleInputValidation): the first code it fails with, or None."""
    age = requirement["maximumAgeSeconds"]
    if age is not None and (type(age) is not int or age <= 0):
        raise ValueError("Invalid maximum age")
    if type(requirement["allowUncertainQuality"]) is not bool:
        raise ValueError("Invalid quality policy")
    timestamp = _time(item["timestampUtc"])
    if requirement["access"] not in ("Current", "History"):
        return "EXECUTION_INPUT_ACCESS_UNSUPPORTED"
    if timestamp == _DEFAULT_TIME:
        return "EXECUTION_INPUT_TIMESTAMP_INVALID"
    if not _same(item["quantity"], requirement["quantity"]):
        return "EXECUTION_INPUT_QUANTITY_MISMATCH"
    if requirement.get("canonicalUnit") is not None and not _same(item["unit"], requirement["canonicalUnit"]):
        return "EXECUTION_INPUT_UNIT_MISMATCH"
    if not _same(item["quality"], "Good") and not (requirement["allowUncertainQuality"] and _same(item["quality"], "Uncertain")):
        return "EXECUTION_INPUT_QUALITY_REJECTED"
    if timestamp > now + timedelta(seconds=30):
        return "EXECUTION_INPUT_FUTURE"
    if age is not None and now - timestamp > timedelta(seconds=age):
        return "EXECUTION_INPUT_STALE"
    return None


def _starter(context: dict) -> dict:
    from well_input_check import execute
    return execute(context)


def evaluate(context: dict, manifest: dict, execute: Callable[[dict], dict] | None = None) -> dict:
    """Admit trusted offline results using the reviewed manifest, never algorithm constants."""
    result = (execute or _starter)(context)
    if result["failureCode"] is not None:
        return result
    try:
        if context["moduleIdentity"] != {"moduleId": manifest["moduleId"], "version": manifest["version"]}:
            raise ValueError("Manifest identity differs from the context")
        now = _time(context["evaluationTimeUtc"])
        for item in context["inputs"]:
            requirement, = [r for r in manifest["dataRequirements"] if r["id"] == item["requirementId"]]
            code = _policy(item, requirement, now)
            if code:
                return _failed(code)
        return result
    except (KeyError, TypeError, ValueError, AttributeError, OverflowError):
        return _failed("CONTEXT_INVALID")


def load(manifest: dict, code: Path) -> Callable[[dict], dict]:
    """The function a Python manifest's entry point names, imported from the code folder."""
    if manifest.get("runtime") != "Python":
        raise ValueError("The project is not a Python module")
    match = _ENTRY_POINT.fullmatch(manifest.get("entryPoint") or "")
    if match is None:
        raise ValueError("The entry point must name a module and function, such as well_check:execute")
    sys.path.insert(0, str(code))
    function = getattr(importlib.import_module(match.group(1)), match.group(2), None)
    if not callable(function):
        raise ValueError("The entry point does not name a function")
    return function


def _exact(code: Path):
    """The rules runtime, whose JSON reader and writer keep numbers exact, when the module runs on it; otherwise None."""
    if not (code / RULES_RUNTIME).is_file():
        return None
    sys.path.insert(0, str(code))
    return importlib.import_module(RULES_RUNTIME[:-3])


def run(path: Path, manifest_path: Path | None = None, project: Path | None = None) -> tuple[str, int]:
    """The report for one fixture, as JSON text, and the exit code: 0 on success, 2 on a failed run."""
    if path.stat().st_size > MAXIMUM_FIXTURE_BYTES:
        raise ValueError("Fixture exceeds 256 KiB")
    code = project / PROJECT_CODE_FOLDER if project is not None else KIT_FOLDER
    if manifest_path is None:
        manifest_path = project / PROJECT_MANIFEST if project is not None else KIT_FOLDER / "manifest.json"
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))
    execute = load(manifest, code) if project is not None else None
    runtime = _exact(code) if project is not None else None
    text = path.read_text(encoding="utf-8")
    envelope = json.loads(text, parse_float=Decimal) if runtime is not None else json.loads(text)
    if type(envelope.get("contractVersion")) is not int or envelope["contractVersion"] != 1:
        raise ValueError("Only contractVersion 1 is supported")
    context = envelope["context"]
    result = evaluate(context, manifest, execute)
    report = {"contractVersion": 1, "mode": "OfflineShadow", "context": context, "result": result}
    written = runtime.dumps(report, indent=2) if runtime is not None else json.dumps(report, indent=2, allow_nan=False)
    return written, 0 if result["failureCode"] is None else 2


def main() -> int:
    arguments = sys.argv[1:]
    project = None
    if "--project" in arguments:
        index = arguments.index("--project")
        project = Path(arguments[index + 1]) if index + 1 < len(arguments) else None
        arguments = arguments[:index] + arguments[index + 2:] if project is not None else []
    if len(arguments) not in (1, 2):
        print("Usage: python run_offline.py <fixture.json> [reviewed-manifest.json] [--project <project-folder>]", file=sys.stderr)
        return 2
    try:
        report, code = run(Path(arguments[0]), Path(arguments[1]) if len(arguments) == 2 else None, project)
        print(report)
        return code
    except (OSError, ValueError, KeyError, TypeError, AttributeError, ImportError) as error:
        print(f"Invalid offline fixture or project: {type(error).__name__}", file=sys.stderr)
        return 2


if __name__ == "__main__":
    sys.exit(main())
