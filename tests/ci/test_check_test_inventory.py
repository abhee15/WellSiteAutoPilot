"""Negative and positive tests for the test inventory guard."""
import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "tools" / "ci"))
import check_test_inventory as inventory

CI = """name: CI
jobs:
  unit:
    steps:
      - run: dotnet-coverage collect --nologo --session-id wsa-ci --server-mode --background
      - run: dotnet-coverage connect --nologo wsa-ci "dotnet run --project tests/App.Tests/App.Tests.csproj"
      - run: dotnet-coverage shutdown --nologo wsa-ci
      - run: python -m unittest discover -s tests/ci -p 'test_*.py'
  ci-passed:
    needs:
      - unit
"""


def write(root: Path, relative: str, text: str = "") -> None:
    path = root / relative
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")


class TestInventoryTests(unittest.TestCase):
    def setUp(self):
        self.directory = tempfile.TemporaryDirectory()
        self.root = Path(self.directory.name)
        write(self.root, "WellSiteAutoPilot.slnx",
              '<Solution><Project Path="src/App/App.csproj" /><Project Path="tests/App.Tests/App.Tests.csproj" />'
              '<Project Path="tests/Live.Validation/Live.Validation.csproj" /></Solution>')
        write(self.root, "dev/WellSiteAutoPilot.Dev.slnx", "<Solution />")
        for project in ("src/App/App.csproj", "tests/App.Tests/App.Tests.csproj", "tests/Live.Validation/Live.Validation.csproj"):
            write(self.root, project, "<Project />")
        write(self.root, ".github/workflows/ci.yml", CI)
        write(self.root, "tools/ci/test-inventory.json", json.dumps({"liveOnly": {"Live.Validation": "Needs a live provider."}}))
        write(self.root, "src/web/package.json", json.dumps({"scripts": {"test:ui": "node --test tests/*.test.mjs"}}))
        write(self.root, "src/web/vitest.config.ts", "test: { include: ['tests/interaction/**/*.test.tsx'] }")
        write(self.root, "src/web/tests/a.test.mjs")
        write(self.root, "src/web/tests/interaction/deep/b.test.tsx")
        write(self.root, "tests/ci/test_guard.py")

    def tearDown(self):
        self.directory.cleanup()

    def test_complete_inventory_passes(self):
        self.assertEqual(inventory.check(self.root), [])

    def test_project_outside_every_solution_fails(self):
        write(self.root, "tools/Probe/Probe.csproj", "<Project />")
        self.assertTrue(any("tools/Probe/Probe.csproj is in no solution" in e for e in inventory.check(self.root)))

    def test_test_project_that_no_workflow_runs_fails(self):
        write(self.root, "tests/Orphan.Tests/Orphan.Tests.csproj", "<Project />")
        write(self.root, "WellSiteAutoPilot.slnx", (self.root / "WellSiteAutoPilot.slnx").read_text().replace(
            "</Solution>", '<Project Path="tests/Orphan.Tests/Orphan.Tests.csproj" /></Solution>'))
        self.assertTrue(any("tests/Orphan.Tests is run by no step of .github/workflows/ci.yml" in e for e in inventory.check(self.root)))

    def test_test_project_named_only_by_a_path_filter_or_side_workflow_fails(self):
        ci = CI.replace('      - run: dotnet-coverage connect --nologo wsa-ci "dotnet run --project tests/App.Tests/App.Tests.csproj"\n', "")
        write(self.root, ".github/workflows/ci.yml", ci)
        write(self.root, ".github/workflows/side.yml",
              "on:\n  pull_request:\n    paths:\n      - 'tests/App.Tests/**'\n"
              "jobs:\n  side:\n    steps:\n      - run: dotnet run --project tests/App.Tests\n")
        self.assertTrue(any("tests/App.Tests is run by no step of .github/workflows/ci.yml" in e
                            for e in inventory.check(self.root)))

    def test_commented_out_run_does_not_count(self):
        ci = CI.replace('      - run: dotnet-coverage connect', '      # - run: dotnet-coverage connect')
        write(self.root, ".github/workflows/ci.yml", ci)
        self.assertTrue(any("tests/App.Tests is run by no step" in e for e in inventory.check(self.root)))

    def test_live_only_project_that_a_side_workflow_runs_fails(self):
        write(self.root, ".github/workflows/side.yml",
              "jobs:\n  side:\n    steps:\n      - run: dotnet run --project tests/Live.Validation\n")
        self.assertTrue(any("tests/Live.Validation is declared live-only but a workflow runs it" in e
                            for e in inventory.check(self.root)))

    def test_live_only_project_needs_a_reason_and_must_exist(self):
        write(self.root, "tools/ci/test-inventory.json", json.dumps({"liveOnly": {"Live.Validation": " ", "Gone": "x"}}))
        errors = inventory.check(self.root)
        self.assertTrue(any("gives no reason" in e for e in errors))
        self.assertTrue(any("tests/Gone does not exist" in e for e in errors))

    def test_unmeasured_dotnet_run_fails(self):
        write(self.root, ".github/workflows/ci.yml", CI + "      - run: dotnet run --project src/App/App.csproj\n")
        self.assertTrue(any("must go through `dotnet-coverage connect" in e for e in inventory.check(self.root)))

    def test_measured_run_after_the_session_is_collected_fails(self):
        moved = CI.replace(
            '      - run: dotnet-coverage shutdown --nologo wsa-ci\n', '').replace(
            '      - run: python', '      - run: dotnet-coverage shutdown --nologo wsa-ci\n'
            '      - run: dotnet-coverage connect --nologo wsa-ci "dotnet run --project tests/App.Tests/App.Tests.csproj"\n'
            '      - run: python')
        moved = moved.replace(
            '      - run: dotnet-coverage connect --nologo wsa-ci "dotnet run --project tests/App.Tests/App.Tests.csproj"\n'
            '      - run: dotnet-coverage shutdown', '      - run: dotnet-coverage shutdown', 1)
        write(self.root, ".github/workflows/ci.yml", moved)
        self.assertTrue(any("after its coverage session is collected" in e for e in inventory.check(self.root)))

    def test_measured_run_in_a_job_without_a_session_fails(self):
        write(self.root, ".github/workflows/ci.yml", CI.replace(
            "      - run: dotnet-coverage collect --nologo --session-id wsa-ci --server-mode --background\n", ""))
        self.assertTrue(any("before its coverage session starts" in e for e in inventory.check(self.root)))

    def test_workflow_file_that_does_not_exist_fails(self):
        write(self.root, ".github/workflows/ci.yml", CI + "      - run: python tools/ci/gone.py\n")
        self.assertTrue(any("tools/ci/gone.py, which does not exist" in e for e in inventory.check(self.root)))

    def test_workflow_file_that_git_ignores_fails(self):
        write(self.root, ".github/workflows/ci.yml", CI + "      - run: cat tools/ci/coverage/baseline.json\n")
        write(self.root, "tools/ci/coverage/baseline.json", "{}")
        write(self.root, ".gitignore", "coverage/\n")
        subprocess.run(["git", "init", "-q"], cwd=self.root, check=True)
        subprocess.run(["git", "add", "-A"], cwd=self.root, check=True)
        self.assertTrue(any("which git does not track" in e for e in inventory.check(self.root)))

    def test_frontend_test_outside_runner_globs_fails(self):
        write(self.root, "src/web/tests/nested/c.test.mjs")
        write(self.root, "src/web/src/d.test.ts")
        errors = inventory.check(self.root)
        self.assertTrue(any("src/web/tests/nested/c.test.mjs matches no" in e for e in errors))
        self.assertTrue(any("src/web/src/d.test.ts matches no" in e for e in errors))

    def test_python_test_outside_discovered_directories_fails(self):
        write(self.root, "src/worker/tests/test_main.py")
        self.assertTrue(any("src/worker/tests/test_main.py is in no directory" in e for e in inventory.check(self.root)))

    def test_job_missing_from_aggregate_fails(self):
        write(self.root, ".github/workflows/ci.yml", CI + "  extra:\n    steps: []\n")
        self.assertTrue(any("does not need `extra`" in e for e in inventory.check(self.root)))


if __name__ == "__main__":
    unittest.main()
