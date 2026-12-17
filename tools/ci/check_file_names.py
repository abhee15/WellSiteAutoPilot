#!/usr/bin/env python3
"""File naming rules for the web app, and case-only name clashes anywhere in the repository.

The rules are documented in docs/engineering-conventions.md ("File names"). Each one names the drift it prevents:

- Web source (src/web/src): a .tsx file holds React components and is PascalCase, named after its main component
  (AuthoringFlow.tsx). A .ts file holds other code (helpers, models, hooks) and is camelCase (navigationGuard.ts,
  useRuleDiagnostics.ts). A stylesheet is camelCase, named after the component or area it styles (dataTable.css).
  Without this, the same kind of file gets named three ways.
- Web tests and scripts (src/web/tests, src/web/scripts): every file is kebab-case and named after the behaviour it
  checks (authoring-unsaved-guard.test.tsx), never after the source module's camelCase name.
- Web folders (src/web/src, src/web/tests, src/web/scripts): kebab-case.
- Whole repository: no two tracked paths may differ only by letter case. Windows and macOS treat them as one file,
  so a case-only clash breaks a checkout or the Windows CI runner.

Dependency-free; the caller supplies the tracked paths (git ls-files) so tests can pass any list.
"""
from __future__ import annotations

from collections import defaultdict
import re

WEB = "src/web/"
WEB_SOURCE = "src/web/src/"
WEB_KEBAB_ROOTS = ("src/web/tests/", "src/web/scripts/")
GENERATED = "src/web/src/api/generated/"

PASCAL = re.compile(r"[A-Z][A-Za-z0-9]*")
CAMEL = re.compile(r"[a-z][A-Za-z0-9]*")
KEBAB = re.compile(r"[a-z0-9]+(?:-[a-z0-9]+)*")

# Narrow, reasoned exceptions. Add one only with the reason beside it.
EXCEPTIONS = {
    # Vite's entry point keeps the name every Vite and React template uses.
    "src/web/src/main.tsx": "Vite entry point",
    # Holds several small shared components (SummaryCard, PanelHeader, EmptyRow), so no one component names it.
    "src/web/src/components/common.tsx": "several small shared components",
}


def _stem(name: str) -> str:
    """The part before the first dot: role-matrix.test.tsx -> role-matrix, vite-env.d.ts -> vite-env."""
    return name.split(".", 1)[0]


def _web_file_error(path: str) -> str | None:
    name = path.rsplit("/", 1)[-1]
    stem = _stem(name)
    if path.startswith(WEB_SOURCE):
        if name.endswith(".d.ts"):
            expected, pattern = "kebab-case (a type declaration file)", KEBAB
        elif name.endswith(".tsx"):
            expected, pattern = "PascalCase (a .tsx file holds React components)", PASCAL
        elif name.endswith(".ts"):
            expected, pattern = "camelCase (a .ts file holds helpers, models or hooks)", CAMEL
        elif name.endswith(".css"):
            expected, pattern = "camelCase (a stylesheet is named after the component or area it styles)", CAMEL
        else:
            return None
    elif path.startswith(WEB_KEBAB_ROOTS):
        expected, pattern = "kebab-case (web tests and scripts are named after what they check or do)", KEBAB
    else:
        return None
    if pattern.fullmatch(stem):
        return None
    return f"{path}: file name must be {expected}"


def _web_folder_errors(paths: list[str]) -> list[str]:
    folders: set[str] = set()
    for path in paths:
        for root in (WEB_SOURCE, *WEB_KEBAB_ROOTS):
            if path.startswith(root):
                parts = path[len(root):].split("/")[:-1]
                folders.update(root + "/".join(parts[: index + 1]) for index in range(len(parts)))
    return [f"{folder}/: folder name must be kebab-case"
            for folder in sorted(folders)
            if not folder.startswith(GENERATED) and not KEBAB.fullmatch(folder.rsplit("/", 1)[-1])]


def validate_case_clashes(paths: list[str]) -> list[str]:
    """Two tracked paths (or folders) that differ only by letter case are one path on Windows and macOS."""
    spellings: dict[str, set[str]] = defaultdict(set)
    for path in paths:
        parts = path.split("/")
        for index in range(len(parts)):
            prefix = "/".join(parts[: index + 1])
            spellings[prefix.lower()].add(prefix)
    errors: list[str] = []
    clashed: set[str] = set()
    for lowered, found in sorted(spellings.items()):
        if len(found) < 2:
            continue
        # Report the clashing folder once, not every file below it.
        if any(lowered.startswith(parent + "/") for parent in clashed):
            continue
        clashed.add(lowered)
        errors.append(f"paths differ only by letter case: {', '.join(sorted(found))}")
    return errors


def validate_file_names(paths: list[str]) -> list[str]:
    normalized = sorted({path.replace("\\", "/") for path in paths})
    web = [path for path in normalized if path.startswith(WEB) and not path.startswith(GENERATED)]
    errors = [error for path in web if path not in EXCEPTIONS and (error := _web_file_error(path))]
    errors += _web_folder_errors(web)
    errors += validate_case_clashes(normalized)
    return errors
