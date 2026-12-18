"""Positive and negative tests for the web file naming rules and the case-clash check."""
from pathlib import Path
import sys
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "tools" / "ci"))
import check_file_names as names


def errors_for(*paths):
    return names.validate_file_names(list(paths))


class WebSourceNames(unittest.TestCase):
    def test_accepts_the_repository_conventions(self):
        self.assertEqual(errors_for(
            "src/web/src/App.tsx",
            "src/web/src/views/AuthoringFlow.tsx",
            "src/web/src/views/authoringSavedCopy.ts",
            "src/web/src/views/useRuleDiagnostics.ts",
            "src/web/src/localization.ts",
            "src/web/src/components/dataTable.css",
            "src/web/src/styles.css",
            "src/web/src/vite-env.d.ts",
        ), [])

    def test_component_file_must_be_pascal_case(self):
        for path in ("src/web/src/views/authoringFlow.tsx", "src/web/src/views/authoring-flow.tsx"):
            with self.subTest(path=path):
                errors = errors_for(path)
                self.assertEqual(len(errors), 1)
                self.assertIn("PascalCase", errors[0])

    def test_other_code_must_be_camel_case(self):
        for path in ("src/web/src/NavigationGuard.ts", "src/web/src/navigation-guard.ts", "src/web/src/navigation_guard.ts"):
            with self.subTest(path=path):
                errors = errors_for(path)
                self.assertEqual(len(errors), 1)
                self.assertIn("camelCase", errors[0])

    def test_stylesheet_must_be_camel_case(self):
        errors = errors_for("src/web/src/styles/navigation-layouts.css")
        self.assertEqual(len(errors), 1)
        self.assertIn("stylesheet", errors[0])

    def test_documented_exceptions_and_generated_client_are_skipped(self):
        self.assertEqual(errors_for(
            "src/web/src/main.tsx",
            "src/web/src/components/common.tsx",
            "src/web/src/api/generated/v1/types.gen.ts",
            "src/web/src/api/generated/README.md",
        ), [])

    def test_exceptions_are_exact_paths_not_names(self):
        self.assertEqual(len(errors_for("src/web/src/views/common.tsx")), 1)


class WebTestAndScriptNames(unittest.TestCase):
    def test_accepts_kebab_case(self):
        self.assertEqual(errors_for(
            "src/web/tests/interaction/authoring-unsaved-guard.test.tsx",
            "src/web/tests/interaction/setup.ts",
            "src/web/tests/interaction/role-personas.ts",
            "src/web/tests/prettier-baseline.json",
            "src/web/tests/visual/run-history.html",
            "src/web/tests/lib/theme-tokens.mjs",
            "src/web/scripts/generate-rules-contract.mjs",
        ), [])

    def test_camel_case_test_named_after_a_module_is_rejected(self):
        errors = errors_for("src/web/tests/interaction/authoringSavedCopy.test.tsx")
        self.assertEqual(len(errors), 1)
        self.assertIn("kebab-case", errors[0])

    def test_test_helpers_and_scripts_are_checked_too(self):
        errors = errors_for("src/web/tests/interaction/rolePersonas.ts", "src/web/scripts/LocalChecks.mjs")
        self.assertEqual(len(errors), 2)

    def test_other_web_files_are_not_checked(self):
        self.assertEqual(errors_for("src/web/vite.config.ts", "src/web/eslint.config.mjs", "src/web/package.json"), [])


class FolderNames(unittest.TestCase):
    def test_web_folders_must_be_kebab_case(self):
        errors = errors_for("src/web/src/sharedForms/FormRow.tsx", "src/web/tests/Interaction/a-b.test.tsx")
        self.assertEqual(errors, [
            "src/web/src/sharedForms/: folder name must be kebab-case",
            "src/web/tests/Interaction/: folder name must be kebab-case",
        ])

    def test_generated_folders_are_skipped(self):
        self.assertEqual(errors_for("src/web/src/api/generated/v1/client/index.ts"), [])


class CaseClashes(unittest.TestCase):
    def test_paths_that_differ_only_by_case_are_rejected_anywhere(self):
        errors = names.validate_case_clashes(["docs/Plan.md", "docs/plan.md", "src/a.cs"])
        self.assertEqual(errors, ["paths differ only by letter case: docs/Plan.md, docs/plan.md"])

    def test_folder_clash_is_reported_once(self):
        errors = names.validate_case_clashes(["tools/Ci/a.py", "tools/ci/b.py", "tools/ci/c.py"])
        self.assertEqual(errors, ["paths differ only by letter case: tools/Ci, tools/ci"])

    def test_distinct_names_pass(self):
        self.assertEqual(names.validate_case_clashes(["src/web/src/views/Assets.tsx", "src/web/src/views/assetsPage.ts"]), [])


if __name__ == "__main__":
    unittest.main()
