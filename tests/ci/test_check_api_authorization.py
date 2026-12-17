"""Positive and negative regressions for reviewed HTTP authorization metadata."""
from pathlib import Path
import sys
import tempfile
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[2] / "tools" / "ci"))
import check_api_authorization as api_authorization

ROOT = Path(__file__).resolve().parents[2]
# Program.cs with the endpoint files it registers spliced in, as CI checks it.
PROGRAM, SPLICE_ERRORS = api_authorization.api_source(ROOT)


class ApiAuthorizationInventoryTests(unittest.TestCase):
    def test_current_api_matches_reviewed_inventory(self):
        self.assertEqual(SPLICE_ERRORS, [])
        self.assertEqual(api_authorization.validate_routes(PROGRAM), [])
        self.assertEqual(len(api_authorization.EXPECTED_ENDPOINTS), 131)

    def test_raw_execution_dispatch_cannot_be_reintroduced(self):
        original = 'app.MapHealthChecks("/health/live"'
        altered = PROGRAM.replace(
            original,
            'v1.MapPost("/executions/shadow", () => Results.Ok())'
            '.WithName("RequestShadowExecution")'
            '.RequireAuthorization(WellSitePolicies.ExecutionsRequest);\n' + original,
            1,
        )
        self.assertIn("Unreviewed API route: POST /executions/shadow",
                      "\n".join(api_authorization.validate_routes(altered)))

    def test_new_unreviewed_endpoint_is_rejected(self):
        original = 'app.MapHealthChecks("/health/live"'
        self.assertIn(original, PROGRAM)
        altered = PROGRAM.replace(
            original,
            'v1.MapGet("/unreviewed", () => Results.Ok()).WithName("Unreviewed");\n'
            + original,
            1,
        )
        self.assertIn("Unreviewed API route: GET /unreviewed",
                      "\n".join(api_authorization.validate_routes(altered)))

    def test_removing_named_permission_is_rejected(self):
        original = '.WithName("ListAssets")\n    .RequireAuthorization(WellSitePolicies.AssetsRead)'
        self.assertIn(original, PROGRAM)
        altered = PROGRAM.replace(original, '.WithName("ListAssets")', 1)
        self.assertIn("expected exactly one WellSitePolicies.AssetsRead",
                      "\n".join(api_authorization.validate_routes(altered)))

    def test_wrong_permission_is_rejected(self):
        original = '.WithName("ListAssets")\n    .RequireAuthorization(WellSitePolicies.AssetsRead)'
        self.assertIn(original, PROGRAM)
        altered = PROGRAM.replace(
            original,
            '.WithName("ListAssets")\n    .RequireAuthorization(WellSitePolicies.AssetsManage)',
            1,
        )
        self.assertIn("expected exactly one WellSitePolicies.AssetsRead",
                      "\n".join(api_authorization.validate_routes(altered)))

    def test_anonymous_bypass_is_rejected(self):
        original = '.WithName("GetAsset")\n    .RequireAuthorization(WellSitePolicies.AssetsRead)'
        self.assertIn(original, PROGRAM)
        altered = PROGRAM.replace(
            original, original + '\n    .AllowAnonymous()', 1
        )
        self.assertIn("protected API must not allow anonymous access",
                      "\n".join(api_authorization.validate_routes(altered)))

    def test_group_authentication_removal_is_rejected(self):
        original = '    .HasApiVersion(1.0)\n    .RequireAuthorization();'
        self.assertIn(original, PROGRAM)
        altered = PROGRAM.replace(original, '    .HasApiVersion(1.0);', 1)
        self.assertIn("Product v1 API group must require authentication",
                      "\n".join(api_authorization.validate_routes(altered)))

    def test_middleware_order_is_checked(self):
        self.assertIn("app.UseAuthorization();", PROGRAM)
        altered = PROGRAM.replace("app.UseAuthorization();", "", 1)
        self.assertIn("Authentication middleware must precede authorization",
                      "\n".join(api_authorization.validate_routes(altered)))

    def test_unreviewed_root_api_endpoint_is_rejected(self):
        original = 'app.MapHealthChecks("/health/live"'
        altered = PROGRAM.replace(
            original, 'app.MapGet("/internal-secret", () => Results.Ok());\n' + original,
            1,
        )
        self.assertIn("outside the reviewed v1 group",
                      "\n".join(api_authorization.validate_routes(altered)))

    def test_deleting_known_route_is_rejected(self):
        original = 'v1.MapGet(\n    "/system/info"'
        self.assertIn(original, PROGRAM)
        altered = PROGRAM.replace(original, 'unmapped.MapGet(\n    "/system/info"', 1)
        messages = "\n".join(api_authorization.validate_routes(altered))
        self.assertIn("Reviewed API route missing: GET /system/info", messages)

    def test_renamed_endpoint_requires_review(self):
        original = '.WithName("ListAssets")'
        self.assertIn(original, PROGRAM)
        altered = PROGRAM.replace(original, '.WithName("ListAllAssets")', 1)
        self.assertIn("expected endpoint name ListAssets",
                      "\n".join(api_authorization.validate_routes(altered)))


class EndpointFileTests(unittest.TestCase):
    """Routes kept beside Program.cs are reviewed exactly like those in it."""

    def _root(self, files: dict[str, str]) -> Path:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        root = Path(directory.name)
        for name, text in files.items():
            path = root / name
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_text(text, encoding="utf-8")
        return root

    def _transfer(self) -> str:
        return (ROOT / api_authorization.SERVER / "Logic/ModuleProjectTransferEndpoints.cs").read_text(encoding="utf-8")

    def _program(self) -> str:
        return (ROOT / api_authorization.PROGRAM).read_text(encoding="utf-8")

    def test_registered_file_is_spliced_and_checked(self):
        source, errors = api_authorization.api_source(self._root({
            api_authorization.PROGRAM: self._program(),
            api_authorization.SERVER + "/Logic/ModuleProjectTransferEndpoints.cs":
                self._transfer().replace("WellSitePolicies.GuidedDraftManage", "WellSitePolicies.AssetsRead", 1),
        }))
        self.assertEqual(errors, [])
        self.assertIn("expected exactly one WellSitePolicies.GuidedDraftManage",
                      "\n".join(api_authorization.validate_routes(source)))

    def test_unregistered_file_is_rejected(self):
        _, errors = api_authorization.api_source(self._root({
            api_authorization.PROGRAM: self._program().replace("v1.MapModuleProjectTransfer();", "", 1),
            api_authorization.SERVER + "/Logic/ModuleProjectTransferEndpoints.cs": self._transfer(),
        }))
        self.assertIn("must register it exactly once with v1.MapModuleProjectTransfer();", "\n".join(errors))

    def test_routes_outside_a_v1_extension_are_rejected(self):
        _, errors = api_authorization.api_source(self._root({
            api_authorization.PROGRAM: self._program(),
            api_authorization.SERVER + "/Hidden.cs":
                'static class Hidden { static void Map(WebApplication app) => app.MapGet("/hidden", () => 1); }',
        }))
        self.assertIn("Hidden.cs maps routes outside Program.cs", "\n".join(errors))


if __name__ == "__main__":
    unittest.main()
