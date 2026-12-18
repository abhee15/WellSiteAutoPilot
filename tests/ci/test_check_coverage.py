"""Tests for the coverage ratchet: merging reports across runners and the baseline rules."""
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "tools" / "ci"))
import check_coverage as coverage

REPORT = """<coverage><packages><package name="App"><classes>
<class name="A" filename="{path}"><lines>{lines}</lines></class>
</classes></package></packages></coverage>"""


def line(number: int, hits: int) -> str:
    return f'<line number="{number}" hits="{hits}" />'


class CoverageTests(unittest.TestCase):
    def test_reports_from_different_runners_merge_by_repo_path(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "src/App").mkdir(parents=True)
            (root / "src/App/A.cs").write_text("", encoding="utf-8")
            windows = root / "windows.xml"
            linux = root / "linux.xml"
            windows.write_text(REPORT.format(path=r"D:\a\Repo\Repo\src\App\A.cs", lines=line(1, 1) + line(2, 0)), encoding="utf-8")
            linux.write_text(REPORT.format(path="/home/runner/work/Repo/Repo/src/App/A.cs", lines=line(2, 3) + line(3, 0)), encoding="utf-8")
            self.assertEqual(coverage.merge_cobertura([str(windows), str(linux)], root), (2, 3, {"App": (2, 3)}))

    def test_product_assembly_no_test_loads_must_be_declared(self):
        expected = ["App", "Idle", "Simulator"]
        measured = {"App": (2, 3)}
        errors = coverage.unmeasured(expected, measured, {"unmeasured": {"Simulator": "Test double."}})
        self.assertEqual(len(errors), 1)
        self.assertIn("Idle is loaded by no CI test", errors[0])
        stale = coverage.unmeasured(expected, measured, {"unmeasured": {"App": "Old.", "Idle": "x", "Simulator": "y", "Gone": "z"}})
        self.assertTrue(any("App is now measured" in e for e in stale))
        self.assertTrue(any("Gone as unmeasured" in e for e in stale))

    def test_drop_beyond_tolerance_fails_and_small_drop_passes(self):
        baseline = {"tolerance": 0.002, "dotnet": {"lineRate": 0.5}}
        self.assertEqual(coverage.compare({"dotnet": 0.499}, baseline), [])
        errors = coverage.compare({"dotnet": 0.49}, baseline)
        self.assertEqual(len(errors), 1)
        self.assertIn("dotnet line coverage", errors[0])

    def test_rise_suggests_raising_the_baseline(self):
        baseline = {"dotnet": {"lineRate": 0.5}}
        self.assertEqual(coverage.raise_hints({"dotnet": 0.501}, baseline), [])
        hints = coverage.raise_hints({"dotnet": 0.51}, baseline)
        self.assertEqual(len(hints), 1)
        self.assertIn("dotnet", hints[0])

    def test_baseline_can_only_be_lowered_with_a_new_reason(self):
        base = {"reason": "a", "tolerance": 0.002, "dotnet": {"lineRate": 0.5}}
        raised = {**base, "dotnet": {"lineRate": 0.6}}
        lowered = {**base, "dotnet": {"lineRate": 0.45}}
        widened = {**base, "tolerance": 0.05}
        self.assertEqual(coverage.lowered(base, raised), [])
        self.assertEqual(len(coverage.lowered(base, lowered)), 1)
        self.assertEqual(len(coverage.lowered(base, widened)), 1)
        self.assertEqual(coverage.lowered(base, {**lowered, "reason": "Removed the legacy importer."}), [])

    def test_frontend_thresholds_can_only_be_lowered_with_a_new_reason(self):
        base = "coverage: { thresholds: { lines: 83, statements: 79, functions: 78, branches: 69 } }"
        raised = base.replace("lines: 83", "lines: 85")
        lowered = base.replace("branches: 69", "branches: 60")
        self.assertEqual(coverage.lowered_thresholds(base, raised, reason_changed=False), [])
        errors = coverage.lowered_thresholds(base, lowered, reason_changed=False)
        self.assertEqual(len(errors), 1)
        self.assertIn("`branches`", errors[0])
        self.assertEqual(len(coverage.lowered_thresholds(base, "coverage: {}", reason_changed=False)), 4)
        self.assertEqual(coverage.lowered_thresholds(base, lowered, reason_changed=True), [])


if __name__ == "__main__":
    unittest.main()
