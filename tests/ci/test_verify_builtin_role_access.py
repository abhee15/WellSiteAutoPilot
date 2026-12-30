"""Regressions for the live built-in role check: what it reads from the source and how it judges each answer."""
from pathlib import Path
import shutil
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "tools" / "ci"))
import verify_builtin_role_access as roles

ROOT = Path(__file__).resolve().parents[2]


class SourceReadingTests(unittest.TestCase):
    def test_built_in_roles_are_read_from_the_role_map(self):
        catalog = set(roles.permission_catalog().values())
        built_in = roles.built_in_role_permissions()
        self.assertEqual(set(built_in), {"Admin", "Engineer", "Operator"})
        self.assertEqual(built_in["Admin"], catalog)
        # The personas nest: whatever an Operator may do an Engineer may do, and an Admin may do everything.
        self.assertLess(built_in["Operator"], built_in["Engineer"])
        self.assertLess(built_in["Engineer"], built_in["Admin"])
        for privileged in ("security.manage", "control.manage", "logic.authoring.manage"):
            self.assertNotIn(privileged, built_in["Engineer"])
        self.assertIn("recommendations.decide", built_in["Operator"])
        self.assertNotIn("configured-logic.manage", built_in["Operator"])

    def test_every_reviewed_route_resolves_to_permissions(self):
        catalog = set(roles.permission_catalog().values())
        routes = roles.reviewed_routes()
        self.assertEqual(len(routes), 135)
        for method, route, _name, required in routes:
            self.assertTrue(set(required) <= catalog, f"{method} {route} needs {required}")
        open_to_all = {(method, route) for method, route, _name, required in routes if not required}
        self.assertEqual(open_to_all, {("GET", "/system/health"), ("GET", "/security/me")})

    def test_any_of_policies_are_understood(self):
        self.assertEqual(roles.policy_permissions()["SystemStatusRead"], ("connections.read", "security.manage"))

    def test_an_unfamiliar_policy_shape_is_refused(self):
        with tempfile.TemporaryDirectory() as temp:
            copy = Path(temp)
            for source in (roles.POLICIES, roles.SECURITY / "WellSitePermissions.cs"):
                target = copy / source.relative_to(ROOT)
                target.parent.mkdir(parents=True, exist_ok=True)
                shutil.copy(source, target)
            policies = copy / roles.POLICIES.relative_to(ROOT)
            policies.write_text(policies.read_text(encoding="utf-8").replace(
                "public const string SystemStatusRead",
                'public const string Unreviewed = "custom.policy";\n    public const string SystemStatusRead'),
                encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "Unreviewed"):
                roles.policy_permissions(copy)

    def test_a_role_naming_an_unknown_permission_is_refused(self):
        with tempfile.TemporaryDirectory() as temp:
            copy = Path(temp)
            target = copy / roles.SECURITY.relative_to(ROOT)
            shutil.copytree(roles.SECURITY, target)
            role_map = target / "RolePermissionMap.cs"
            role_map.write_text(role_map.read_text(encoding="utf-8").replace(
                "WellSitePermissions.RecommendationsDecide", "WellSitePermissions.RecommendationsDecideTypo"),
                encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "RecommendationsDecideTypo"):
                roles.built_in_role_permissions(copy)


class AnswerJudgingTests(unittest.TestCase):
    granted = frozenset({"assets.read"})

    def judge(self, required, status, method="GET"):
        return roles.check_route_answer("CI\\someone", method, "/assets", required, self.granted, status)

    def test_answers_that_match_the_role(self):
        self.assertIsNone(self.judge(("assets.manage",), 403, "POST"))
        self.assertIsNone(self.judge(("assets.read",), 404))
        self.assertIsNone(self.judge(("assets.manage", "assets.read"), 200))
        self.assertIsNone(self.judge((), 200))

    def test_a_route_that_lets_in_a_role_without_the_permission_fails(self):
        self.assertIn("lacks assets.manage", self.judge(("assets.manage",), 400, "POST"))

    def test_a_route_that_shuts_out_a_role_with_the_permission_fails(self):
        self.assertIn("holds what the route needs", self.judge(("assets.read",), 403))

    def test_a_probe_that_changes_data_or_crashes_fails(self):
        self.assertIn("changed data", self.judge(("assets.read",), 200, "PUT"))
        self.assertIn("failed with 500", self.judge(("assets.read",), 500))

    def test_probe_paths_name_nothing_real(self):
        path = roles.probe_path("/guided-module-drafts/{id:guid}/submissions/{revision:int}/x/{adapterKey}")
        self.assertNotIn("{", path)
        self.assertRegex(path, r"^/guided-module-drafts/[0-9a-f-]{36}/submissions/1/x/wsa-probe-[0-9a-f]{8}$")


if __name__ == "__main__":
    unittest.main()
