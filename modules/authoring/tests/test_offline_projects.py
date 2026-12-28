"""The Python offline runner on project folders, such as one downloaded from Authoring, and its reviewed input policy.

CI also runs both runners on the projects the app writes from every sample (RulesCodeParityChecks, RulesPythonParityChecks).
"""
from __future__ import annotations

import copy
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "python"))
from run_offline import evaluate  # noqa: E402

GOOD = json.loads((ROOT / "fixtures/python-good.json").read_text())
MANIFEST = json.loads((ROOT / "python/manifest.json").read_text())
SUCCESS = "OBSERVED"

RULES_MODULE = '''
from wsa_rules import (LogicModuleIdentity, Num, RuleFormula, RulesModuleHost, RulesModuleInput, RulesModuleShape,
                       RulesProgram, RulesProgramCalculation, RulesProgramRule)

SHAPE = RulesModuleShape(
    identity=LogicModuleIdentity(module_id="{module}", version="{version}"),
    asset_role="well",
    inputs=[RulesModuleInput(requirement_id="pump-fillage", name="Fillage")],
    program=RulesProgram(
        settings=[],
        calculations=[RulesProgramCalculation(id="Tenth", formula=RuleFormula.for_number(
            "Fillage / 10", lambda values: values.number("Fillage") / Num("10")))],
        rules=[RulesProgramRule(id="Any", when=RuleFormula.for_bool("true", lambda values: True), reason="Seen.",
                                outcome_code="SEEN")]),
    calculation_units={{"Tenth": "%"}})


def execute(context):
    return RulesModuleHost.execute(SHAPE, context)
'''


def succeed(context: dict) -> dict:
    return {"outcomeCode": SUCCESS, "failureCode": None, "engineeringResults": [], "recommendations": [],
            "controlIntents": [], "stateUpdates": {}, "alarmIntents": None, "actionGroups": None, "decisions": None,
            "rule": None}


class Policy(unittest.TestCase):
    """The runner admits outputs under the worker's reviewed input policy (LogicModuleInputValidation)."""

    def outcome(self, change_input=None, change_requirement=None) -> str:
        context = copy.deepcopy(GOOD["context"])
        manifest = copy.deepcopy(MANIFEST)
        if change_input:
            context["inputs"][0].update(change_input)
        if change_requirement:
            manifest["dataRequirements"][0].update(change_requirement)
        return evaluate(context, manifest, succeed)["outcomeCode"]

    def test_codes_follow_the_worker(self):
        self.assertEqual(SUCCESS, self.outcome())
        self.assertEqual(SUCCESS, self.outcome(change_requirement={"access": "History"}))
        self.assertEqual("EXECUTION_INPUT_ACCESS_UNSUPPORTED", self.outcome(change_requirement={"access": "Latest"}))
        self.assertEqual("EXECUTION_INPUT_TIMESTAMP_INVALID", self.outcome(change_input={"timestampUtc": "0001-01-01T00:00:00Z"}))
        self.assertEqual("EXECUTION_INPUT_QUANTITY_MISMATCH", self.outcome(change_input={"quantity": "Load"}))
        self.assertEqual("EXECUTION_INPUT_UNIT_MISMATCH", self.outcome(change_input={"unit": "fraction"}))
        self.assertEqual(SUCCESS, self.outcome(change_input={"unit": "fraction"}, change_requirement={"canonicalUnit": None}))
        self.assertEqual(SUCCESS, self.outcome(change_input={"quantity": "PUMPFILLAGE"}))


class Projects(unittest.TestCase):
    def run_project(self, project: Path, context: dict) -> subprocess.CompletedProcess:
        fixture = project / "fixture.json"
        fixture.write_text(json.dumps({"contractVersion": 1, "context": context}), encoding="utf-8")
        return subprocess.run([sys.executable, str(ROOT / "python/run_offline.py"), str(fixture), "--project", str(project)],
                              capture_output=True, text=True, timeout=20, check=False)

    def project(self, directory: str, manifest: dict, files: dict[str, str]) -> Path:
        project = Path(directory) / "project"
        (project / "code").mkdir(parents=True)
        (project / "module.manifest.json").write_text(json.dumps(manifest), encoding="utf-8")
        for name, text in files.items():
            (project / "code" / name).write_text(text, encoding="utf-8")
        return project

    def test_a_project_runs_its_own_entry_point_under_its_own_manifest(self):
        with tempfile.TemporaryDirectory() as directory:
            manifest = dict(MANIFEST, entryPoint="well_input_check:execute")
            project = self.project(directory, manifest, {"well_input_check.py": (ROOT / "python/well_input_check.py").read_text()})
            process = self.run_project(project, GOOD["context"])
            self.assertEqual(0, process.returncode, process.stderr)
            self.assertEqual("WELL_INPUT_CHECK_COMPLETED", json.loads(process.stdout)["result"]["outcomeCode"])

            stale = copy.deepcopy(GOOD["context"])
            stale["inputs"][0]["timestampUtc"] = "2026-10-22T11:58:00Z"
            process = self.run_project(project, stale)
            self.assertEqual(2, process.returncode)
            self.assertEqual("EXECUTION_INPUT_STALE", json.loads(process.stdout)["result"]["outcomeCode"])

    def test_a_module_on_the_rules_runtime_reads_and_writes_exact_numbers(self):
        with tempfile.TemporaryDirectory() as directory:
            manifest = dict(MANIFEST, entryPoint="logic_module:execute")
            identity = GOOD["context"]["moduleIdentity"]
            project = self.project(directory, manifest, {
                "wsa_rules.py": (ROOT / "python/wsa_rules.py").read_text(),
                "logic_module.py": RULES_MODULE.format(module=identity["moduleId"], version=identity["version"])})
            context = copy.deepcopy(GOOD["context"])
            context["inputs"][0]["value"] = 72.50
            fixture = project / "fixture.json"
            fixture.write_text(json.dumps({"contractVersion": 1, "context": context}).replace("72.5", "72.50"), encoding="utf-8")
            process = subprocess.run([sys.executable, str(ROOT / "python/run_offline.py"), str(fixture), "--project", str(project)],
                                     capture_output=True, text=True, timeout=20, check=False)
            self.assertEqual(0, process.returncode, process.stderr)
            self.assertIn('"value": 72.50', process.stdout)
            self.assertIn('"value": 7.25,', process.stdout)
            self.assertEqual("SEEN", json.loads(process.stdout)["result"]["outcomeCode"])

    def test_a_project_the_runner_cannot_run_is_refused(self):
        with tempfile.TemporaryDirectory() as directory:
            for name, manifest in [("a .NET manifest", dict(MANIFEST, runtime="DotNet", entryPoint="well_input_check:execute")),
                                   ("no function named", dict(MANIFEST, entryPoint="well_input_check")),
                                   ("a missing module", dict(MANIFEST, entryPoint="absent:execute"))]:
                with self.subTest(name):
                    shutil.rmtree(Path(directory) / "project", ignore_errors=True)
                    project = self.project(directory, manifest,
                                           {"well_input_check.py": (ROOT / "python/well_input_check.py").read_text()})
                    process = self.run_project(project, GOOD["context"])
                    self.assertEqual(2, process.returncode)
                    self.assertNotIn("Traceback", process.stderr)


if __name__ == "__main__":
    unittest.main()
