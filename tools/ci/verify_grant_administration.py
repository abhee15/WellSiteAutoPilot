"""Verify the live paired-grant HTTP boundary against the CI Server/PostgreSQL."""
import concurrent.futures
import hashlib
import io
import json
import os
from pathlib import Path
import sys
import threading
import urllib.error
import urllib.request
import uuid
import zipfile

BASE_URL = sys.argv[1] if len(sys.argv) > 1 else "http://127.0.0.1:5080"
ADMIN = r"CI\wsa-admin"
OPERATOR = r"CI\operator-one"
OTHER = r"CI\grant-other"
GROUP_ONLY = r"CI\group-only"
# Adapters the CI Gateway adds beside the shipped ones (the made-up test bench). They are listed and described like any
# adapter, so the shared checks below hold for them too; what they declare is checked by the AssetApiTests --test-adapter-e2e.
TEST_ADAPTERS = [key for key in os.environ.get("WSA_CI_TEST_ADAPTER", "").split(",") if key]


def request(method, path, identity=ADMIN, body=None, expected=200, extra_headers=None):
    headers = {"X-Correlation-ID": "ci-grant-runtime"}
    if identity is not None:
        headers["X-WSA-Test-Identity"] = identity
    if body is not None:
        headers["Content-Type"] = "application/octet-stream" if isinstance(body, bytes) else "application/json"
    headers.update(extra_headers or {})
    message = urllib.request.Request(BASE_URL + "/api/v1" + path,
        data=None if body is None else body if isinstance(body, bytes) else json.dumps(body).encode(), headers=headers, method=method)
    try:
        response = urllib.request.urlopen(message, timeout=20)
    except urllib.error.HTTPError as error:
        response = error
    with response:
        payload = response.read().decode()
        if response.code != expected:
            raise AssertionError(f"{method} {path}: expected {expected}, got {response.code}: {payload}")
        return json.loads(payload) if payload else None


def role(name, permissions):
    return request("POST", "/security/roles", body={"name": name + " " + uuid.uuid4().hex[:10],
        "description": "Paired runtime HTTP fixture", "permissions": permissions}, expected=201)


def grant(user, definition, scope, assets=(), group=False, expected=201):
    path = "/security/directories/windows-ad/group-grants?groupId=" + user if group else "/security/users/" + user + "/grants"
    return request("POST", path, body={"roleId": definition["roleId"],
        "expectedRoleRevision": definition["revision"], "scopeKind": scope, "assetIds": list(assets)}, expected=expected)


def retire(user, assignment):
    return request("PUT", "/security/users/" + user + "/grants/" + assignment["grantId"] + "/deactivate",
        body={"expectedRevision": assignment["revision"]})


admin = request("GET", "/security/me")
operator = request("GET", "/security/me", OPERATOR)
other = request("GET", "/security/me", OTHER)
group_only = request("GET", "/security/me", GROUP_ONLY)
assert "security.manage" in admin["permissions"]
assert operator["permissions"] == other["permissions"] == group_only["permissions"] == []
assert all("roles" not in session and "assetScopeIds" not in session
           for session in [admin, operator, other, group_only])
for identity, status in [(None, 401), (OPERATOR, 403)]:
    for path in ["/assets", "/executions", "/configured-logic", "/recommendations", "/logic-modules",
                 "/security/users", "/security/groups", "/security/roles", "/security/role-permissions", "/security/assets/directory"]:
        request("GET", path, identity, expected=status)

asset_type = request("POST", "/asset-types", body={"key": "ci-runtime-" + uuid.uuid4().hex[:10],
    "displayName": "Grant runtime well", "attributeSchemaJson": '{"type":"object"}'}, expected=201)


def asset(name, parent=None, identity=ADMIN, expected=201):
    return request("POST", "/assets", identity, {"assetTypeId": asset_type["id"], "name": name,
        "parentAssetId": parent, "attributeValuesJson": "{}"}, expected=expected)


first = asset("Runtime A")
second = asset("Runtime B")
outside = asset("Runtime C")
unused_type = request("POST", "/asset-types", body={"key": "unused-runtime-" + uuid.uuid4().hex[:10],
    "displayName": "Unassigned type", "attributeSchemaJson": '{"type":"object"}'}, expected=201)
reader = role("Reader", ["assets.read", "configured-logic.read", "executions.read", "recommendations.read"])
writer = role("Manager", ["assets.manage", "configured-logic.manage", "executions.request", "recommendations.decide"])
read_grant = grant(operator["userId"], reader, "ExactAssets", [first["id"], second["id"]])
write_grant = grant(operator["userId"], writer, "ExactAssets", [first["id"]])
current = request("GET", "/security/me", OPERATOR)
assert set(reader["permissions"] + writer["permissions"]) <= set(current["permissions"])
assert "security.manage" not in current["permissions"]

assert {item["id"] for item in request("GET", "/asset-types", OPERATOR)} == {asset_type["id"]}
request("GET", "/asset-types/" + unused_type["id"], OPERATOR, expected=404)
assert unused_type["id"] in {item["id"] for item in request("GET", "/asset-types")}
visible = request("GET", "/assets", OPERATOR)
assert {item["id"] for item in visible} == {first["id"], second["id"]}
request("GET", "/assets/" + outside["id"], OPERATOR, expected=404)
assert len(request("GET", "/assets?limit=1", OPERATOR)) == 1
request("GET", "/assets?limit=0", OPERATOR, expected=400)
request("GET", "/executions?status=Unrecognized", OPERATOR, expected=400)
request("GET", "/recommendations?limit=101", OPERATOR, expected=400)
capabilities = request("GET", "/assets/capabilities", OPERATOR)
assert capabilities == {"canCreateRoot": False, "canCreateUnderAuthorizedParents": True}
asset("Denied root", identity=OPERATOR, expected=403)
asset("Denied B child", second["id"], OPERATOR, expected=403)
child = asset("Permitted A child", first["id"], OPERATOR)
request("GET", "/assets/" + child["id"], OPERATOR, expected=404)
assert {item["id"] for item in request("GET", "/assets", OPERATOR)} == {first["id"], second["id"]}
# Protected assignment-directory metadata is separate from resource access.
request("GET", "/security/assets/directory", OPERATOR, expected=403)
assert {first["id"], second["id"], outside["id"], child["id"]} <= {
    item["id"] for item in request("GET", "/security/assets/directory?limit=500")}

# Exact/all-Asset permission strings cannot satisfy a deployment-wide operation.
catalog = role("Catalog", ["logic.read", "assets.read"])
resource_catalog = grant(operator["userId"], catalog, "ExactAssets", [first["id"]])
request("GET", "/logic-modules", OPERATOR, expected=403)
global_catalog = grant(operator["userId"], catalog, "DeploymentWide")
request("GET", "/logic-modules", OPERATOR)
retire(operator["userId"], global_catalog)
request("GET", "/logic-modules", OPERATOR, expected=403)
retire(operator["userId"], resource_catalog)

# Guided drafts require the deployment permission and remain private to their owner.
author_role = role("Guided author", ["logic.authoring.manage"])
author_grant = grant(operator["userId"], author_role, "DeploymentWide")
other_author_grant = grant(other["userId"], author_role, "DeploymentWide")
guided_manifest = json.loads((Path(__file__).resolve().parents[2] / "modules/authoring/dotnet/manifest.json").read_text())
# A guided draft is a V2 contract with typed inputs; its rules are what make it runnable.
def number_input(input_id, quantity, unit):
    return {"id":input_id,"assetRole":guided_manifest["assetRequirements"][0]["role"],"quantity":quantity,
        "access":"Current","canonicalUnit":unit,"maximumAgeSeconds":60,"allowUncertainQuality":False,
        "valueSchema":{"schemaId":"authoring." + input_id + ".number/v1","schema":{"type":"number"}},
        "requiredCapability":"engineering.current"}

guided_manifest.update(manifestVersion=2, minimumSdkVersion="1.2.0", entryPoint="contract.unset",
    moduleId="ci.guided-" + uuid.uuid4().hex, commandRequirements=[], outputRequirements=[],
    dataRequirements=[number_input("fillage", "PumpFillage", "%")])
guided_manifest["requiredAdapterKey"] = "foresite"
guided_manifest["assetRequirements"] = [guided_manifest["assetRequirements"][0]]
guided_manifest["assetRequirements"][0].update(minimumCount=1, maximumCount=1)
# Guided authoring builds rules modules: the draft's rules read the declared input by its quantity name.
def guided_rules(low_fillage):
    return json.dumps({
        "parameters": [{"id": "LowFillage", "unit": "%", "default": low_fillage, "minimum": 0, "maximum": 100, "assignable": True}],
        "constraints": [], "calculations": [],
        "rules": [
            {"id": "Low", "when": "PumpFillage < LowFillage", "reason": "Pump fillage is below the limit.",
             "outcomeCode": "LOW_FILLAGE", "title": "Low fillage", "recommend": None},
            {"id": "Normal", "when": "true", "reason": "Pump fillage is within the limit.",
             "outcomeCode": "FILLAGE_NORMAL", "title": "Fillage normal", "recommend": None}]})

def fillage_case(name, value):
    return {"name": name, "values": [{"name": "PumpFillage", "value": value}]}

guided_cases = [fillage_case("Low", 62), fillage_case("At the limit", 70)]
guided_content = {"manifestJson": json.dumps(guided_manifest), "rulesJson": guided_rules(70)}
request("POST", "/guided-module-drafts", GROUP_ONLY, guided_content, expected=403)
providers = request("GET", "/guided-module-drafts/providers", OPERATOR)
assert [item["adapterKey"] for item in providers] == ["cygnet", "foresite", "simulator", *TEST_ADAPTERS] and not providers[0]["currentValuesOnly"] and providers[2]["currentValuesOnly"], providers
assert [source["key"] for source in providers[1]["externalSources"]] == ["wami"] and providers[0]["externalSources"] == [], providers
request("GET", "/guided-module-drafts/providers", GROUP_ONLY, expected=403)
for bad_key in (None, "nonesuch"):
    bad = dict(guided_manifest, requiredAdapterKey=bad_key)
    if bad_key is None:
        del bad["requiredAdapterKey"]
    assert "GUIDED_DRAFT_PROVIDER" in json.dumps(request("POST", "/guided-module-drafts", OPERATOR,
        dict(guided_content, manifestJson=json.dumps(bad)), expected=400)), bad_key
guided = request("POST", "/guided-module-drafts", OPERATOR, guided_content)
guided_url = "/guided-module-drafts/" + guided["id"]
request("GET", guided_url, OTHER, expected=404)
cygnet_draft = request("POST", "/guided-module-drafts", OPERATOR, dict(guided_content,
    manifestJson=json.dumps(dict(guided_manifest, moduleId="ci.cygnet-" + uuid.uuid4().hex, requiredAdapterKey="CygNet"))))
assert json.loads(cygnet_draft["manifestJson"])["requiredAdapterKey"] == "cygnet", cygnet_draft
assert [item["id"] for item in request("GET", "/guided-module-drafts?adapterKey=cygnet", OPERATOR)] == [cygnet_draft["id"]]
assert guided["id"] in [item["id"] for item in request("GET", "/guided-module-drafts?adapterKey=FORESITE", OPERATOR)]
assert cygnet_draft["id"] not in [item["id"] for item in request("GET", "/guided-module-drafts?adapterKey=foresite", OPERATOR)]
request("GET", "/guided-module-drafts?adapterKey=nonesuch", OPERATOR, expected=400)
request("DELETE", "/guided-module-drafts/" + cygnet_draft["id"] + "?expectedRevision=1", OPERATOR, expected=204)
listed = request("GET", "/guided-module-drafts?limit=1", OPERATOR)
assert [(item["id"], item["revision"]) for item in listed] == [(guided["id"], guided["revision"])], listed
assert listed[0]["rulesJson"] == guided["rulesJson"]
assert json.loads(listed[0]["manifestJson"]) == json.loads(guided["manifestJson"])
assert request("GET", "/guided-module-drafts?limit=1", OTHER) == []
preview = {"expectedRevision":1,"values":[{"name":"PumpFillage","value":62}]}
assert request("POST", guided_url + "/rules-preview", OPERATOR, preview)["outcomeCode"] == "LOW_FILLAGE"
assert request("POST", guided_url + "/rules-preview", OPERATOR,
    dict(preview, values=[{"name":"PumpFillage","value":70}]))["outcomeCode"] == "FILLAGE_NORMAL"
request("POST", guided_url + "/rules-preview", OTHER, preview, expected=404)
request("PUT", guided_url, OPERATOR, dict(guided_content, expectedRevision=1,
    manifestJson=json.dumps(dict(guided_manifest, requiredAdapterKey="cygnet"))), expected=400)
assert request("PUT", guided_url, OPERATOR, dict(guided_content, expectedRevision=1))["revision"] == 2
request("PUT", guided_url, OPERATOR, dict(guided_content, expectedRevision=1), expected=409)
request("POST", guided_url + "/rules-preview", OPERATOR, preview, expected=409)
# Run all reports every scenario, passing or not, without submitting; only the owner, at the current revision.
check_cases = {"expectedRevision": 2, "cases": [dict(fillage_case("Low", 62), expectedOutcome="LOW_FILLAGE", expectedReasonCode="NONE"),
    dict(fillage_case("Wrong", 70), expectedOutcome="LOW_FILLAGE"),
    dict(fillage_case("Ghost", 70), expectedCalculations={"Ghost": 1})]}
request("POST", guided_url + "/rules-cases-check", OTHER, check_cases, expected=404)
request("POST", guided_url + "/rules-cases-check", OPERATOR, dict(check_cases, expectedRevision=1), expected=409)
checked = request("POST", guided_url + "/rules-cases-check", OPERATOR, check_cases)["cases"]
assert [(item["name"], item["passed"], item["failureCode"]) for item in checked] == [
    ("Low", True, None), ("Wrong", False, "GUIDED_RULES_EXPECTATION_FAILED"), ("Ghost", False, "GUIDED_RULES_CASES_INVALID")], checked
assert checked[1]["result"]["outcomeCode"] == "FILLAGE_NORMAL" and checked[2]["result"] is None, checked
# Unsaved changes can be tried before saving: with the limit raised to 80, 70 is low, and the saved draft is untouched.
# A try is checked as Save checks it, so it refuses what Save refuses and needs the revision the changes started from.
unsaved = {"manifestJson": json.dumps(guided_manifest), "rulesJson": guided_rules(80)}
at_limit = dict(preview, expectedRevision=2, values=[{"name": "PumpFillage", "value": 70}])
assert request("POST", guided_url + "/rules-preview", OPERATOR, dict(at_limit, unsaved=unsaved))["outcomeCode"] == "LOW_FILLAGE"
assert request("POST", guided_url + "/rules-preview", OPERATOR, at_limit)["outcomeCode"] == "FILLAGE_NORMAL"
checked_unsaved = request("POST", guided_url + "/rules-cases-check", OPERATOR, dict(check_cases, unsaved=unsaved))["cases"]
assert [(item["name"], item["passed"]) for item in checked_unsaved] == [("Low", True), ("Wrong", True), ("Ghost", False)], checked_unsaved
request("POST", guided_url + "/rules-preview", OTHER, dict(at_limit, unsaved=unsaved), expected=404)
request("POST", guided_url + "/rules-preview", OPERATOR, dict(at_limit, expectedRevision=1, unsaved=unsaved), expected=409)
request("POST", guided_url + "/rules-cases-check", OPERATOR, dict(check_cases, expectedRevision=1, unsaved=unsaved), expected=409)
other_provider = dict(unsaved, manifestJson=json.dumps(dict(guided_manifest, requiredAdapterKey="cygnet")))
assert "GUIDED_DRAFT_PROVIDER_IMMUTABLE" in json.dumps(request("POST", guided_url + "/rules-preview", OPERATOR,
    dict(at_limit, unsaved=other_provider), expected=400))
request("POST", guided_url + "/rules-preview", OPERATOR, dict(at_limit, unsaved=dict(unsaved, manifestJson="")), expected=400)
untouched = request("GET", guided_url, OPERATOR)
assert untouched["revision"] == 2 and json.loads(untouched["rulesJson"]) == json.loads(guided["rulesJson"]), untouched
submit = {"expectedRevision":2,"cases":guided_cases}
request("POST", guided_url + "/rules-submit", OTHER, submit, expected=404)
request("POST", guided_url + "/rules-submit", OPERATOR, dict(submit, expectedRevision=1), expected=409)
receipt = request("POST", guided_url + "/rules-submit", OPERATOR, submit)
assert receipt["draftId"] == guided["id"] and receipt["revision"] == 2 and len(receipt["packageSha256"]) == 64
request("POST", guided_url + "/rules-submit", OPERATOR, submit, expected=409)
# A submitted draft is review evidence and cannot be deleted; an unsubmitted one can, by its owner at its current revision.
request("DELETE", guided_url + "?expectedRevision=2", OPERATOR, expected=409)
doomed = request("POST", "/guided-module-drafts", OPERATOR, guided_content)
doomed_url = "/guided-module-drafts/" + doomed["id"]
request("DELETE", doomed_url + "?expectedRevision=1", GROUP_ONLY, expected=403)
request("DELETE", doomed_url + "?expectedRevision=1", OTHER, expected=404)
request("DELETE", doomed_url, OPERATOR, expected=409)
request("DELETE", doomed_url + "?expectedRevision=2", OPERATOR, expected=409)
request("DELETE", doomed_url + "?expectedRevision=1", OPERATOR, expected=204)
request("GET", doomed_url, OPERATOR, expected=404)
request("DELETE", doomed_url + "?expectedRevision=1", OPERATOR, expected=404)
review_url = guided_url + "/submissions/2"
queue_url = "/guided-module-submissions"
request("GET", queue_url, OPERATOR, expected=403)
request("GET", review_url, OPERATOR, expected=403)
review_role = role("Guided reviewer", ["logic.authoring.review"])
review_grant = grant(other["userId"], review_role, "DeploymentWide")
queue = request("GET", queue_url + "?limit=1", OTHER)
assert len(queue) == 1 and queue[0]["submittedAtUtc"], queue
assert {key: value for key, value in queue[0].items() if key != "submittedAtUtc"} == {
    "draftId": guided["id"], "revision": 2, "displayName": guided_manifest["displayName"],
}, queue
assert request("GET", queue_url + "?offset=1&limit=1", OTHER) == []
request("GET", queue_url + "?limit=101", OTHER, expected=400)
reviewed = request("GET", review_url, OTHER)
assert reviewed["packageSha256"] == receipt["packageSha256"]
assert json.loads(reviewed["rulesJson"])["parameters"][0]["default"] == 70, reviewed
assert [item["outcomeCode"] for item in json.loads(reviewed["rulesEvidenceJson"])] == ["LOW_FILLAGE", "FILLAGE_NORMAL"]
changed_guided_content = dict(guided_content, expectedRevision=2,
    manifestJson=json.dumps(dict(guided_manifest, displayName="Edited after change request")),
    rulesJson=guided_rules(71))
# Authors cannot bypass review by editing a pending revision, and only a reviewer can return it for changes.
request("PUT", guided_url, OPERATOR, changed_guided_content, expected=409)
request("POST", review_url + "/request-changes", OPERATOR, {"reason":"Author cannot decide review"}, expected=403)
request("POST", review_url + "/request-changes", OTHER, {"reason":" "}, expected=400)
change_reason = "Add the boundary evidence before approval."
change_request = request("POST", review_url + "/request-changes", OTHER, {"reason":change_reason})
assert change_request["revision"] == 2 and change_request["status"] == "ChangesRequested"
assert change_request["reason"] == change_reason and change_request["decidedAtUtc"], change_request
assert request("GET", queue_url, OTHER) == []
decided_review = request("GET", review_url, OTHER)
assert decided_review["status"] == "ChangesRequested" and decided_review["reason"] == change_reason
assert decided_review["packageSha256"] == reviewed["packageSha256"] and decided_review["rulesEvidenceJson"] == reviewed["rulesEvidenceJson"]
owner_after_request = request("GET", guided_url, OPERATOR)
assert owner_after_request["latestReview"]["revision"] == 2
assert owner_after_request["latestReview"]["status"] == "ChangesRequested"
assert owner_after_request["latestReview"]["reason"] == change_reason

# The author now creates a new revision; the reviewed revision remains immutable and cannot later be approved.
assert request("PUT", guided_url, OPERATOR, changed_guided_content)["revision"] == 3
assert request("GET", review_url, OTHER) == decided_review
request("POST", review_url + "/approve", body={
    "packageSha256":receipt["packageSha256"],"reason":"Stale review must not approve"}, expected=409)

resubmit = {"expectedRevision":3,"cases":guided_cases}
second_receipt = request("POST", guided_url + "/rules-submit", OPERATOR, resubmit)
assert second_receipt["revision"] == 3 and second_receipt["packageSha256"] != receipt["packageSha256"]
second_review_url = guided_url + "/submissions/3"
second_queue = request("GET", queue_url + "?limit=1", OTHER)
assert len(second_queue) == 1 and second_queue[0]["draftId"] == guided["id"] and second_queue[0]["revision"] == 3
second_reviewed = request("GET", second_review_url, OTHER)
assert second_reviewed["status"] == "InReview" and second_reviewed["packageSha256"] == second_receipt["packageSha256"]
assert json.loads(second_reviewed["reviewedManifestJson"])["displayName"] == "Edited after change request"

approve_guided = {"packageSha256":second_receipt["packageSha256"],"reason":"Verified revised immutable guided evidence"}
request("POST", second_review_url + "/approve", OTHER, approve_guided, expected=403)
request("POST", second_review_url + "/approve", body=dict(approve_guided, packageSha256="0" * 64), expected=409)
approved_guided = request("POST", second_review_url + "/approve", body=approve_guided)
assert approved_guided["packageSha256"] == second_receipt["packageSha256"] and approved_guided["isEnabled"]
assert request("POST", second_review_url + "/approve", body=approve_guided)["packageSha256"] == second_receipt["packageSha256"]
assert request("GET", queue_url, OTHER) == []
assert request("GET", second_review_url, OTHER)["status"] == "Approved"

# A code draft: a .NET project written from a draft's rules comes back through import as the importer's own draft, which
# the server builds from its source. It is submitted as code, reviewed as source, and after a request for changes it takes
# the next revision only from a newer copy of its project, never from the rules editor.
def project_zip(entries):
    buffer = io.BytesIO()
    with zipfile.ZipFile(buffer, "w", zipfile.ZIP_DEFLATED) as archive:
        for name, content in entries.items():
            archive.writestr(name, content)
    return buffer.getvalue()

def project_entries(archive_bytes):
    with zipfile.ZipFile(io.BytesIO(archive_bytes)) as archive:
        return {name: archive.read(name) for name in archive.namelist()}

code_source_manifest = dict(guided_manifest, moduleId="ci.guided-code-" + uuid.uuid4().hex, displayName="Code draft journey")
code_source = request("POST", "/guided-module-drafts", OPERATOR, dict(guided_content, manifestJson=json.dumps(code_source_manifest)))
code_source_url = "/guided-module-drafts/" + code_source["id"]
request("GET", code_source_url + "/project?format=dotnet", OTHER, expected=404)
request("GET", code_source_url + "/project?format=nonesuch", OPERATOR, expected=400)
dotnet_project = urllib.request.urlopen(urllib.request.Request(BASE_URL + "/api/v1" + code_source_url + "/project?format=dotnet",
    headers={"X-WSA-Test-Identity": OPERATOR}), timeout=20).read()
code_entries = project_entries(dotnet_project)
code_project_file = next(name for name in code_entries if name.startswith("code/") and name.endswith(".csproj"))
code_namespace = code_project_file.rsplit("/", 1)[1][:-len(".csproj")]
# The same draft as a Python project: the module, its formulas and the rules runtime it runs on, importing as a Python code draft.
request("GET", code_source_url + "/project?format=python", OTHER, expected=404)
python_response = urllib.request.urlopen(urllib.request.Request(BASE_URL + "/api/v1" + code_source_url + "/project?format=python",
    headers={"X-WSA-Test-Identity": OPERATOR}), timeout=20)
assert python_response.headers.get_filename().endswith("-python.zip"), python_response.headers
python_project = python_response.read()
python_entries = project_entries(python_project)
assert {"code/logic_module.py", "code/logic_formulas.py", "code/wsa_rules.py", "code/README.md"} <= set(python_entries), sorted(python_entries)
assert json.loads(python_entries["module.manifest.json"])["entryPoint"] == "logic_module:execute", python_entries["module.manifest.json"]
imported_python = request("POST", "/guided-module-drafts/import", OPERATOR, python_project, expected=201)
assert imported_python["ignoredFiles"] == [], imported_python
python_draft = request("GET", "/guided-module-drafts/" + imported_python["draftId"], OPERATOR)
assert python_draft["codeRuntime"] == "Python" and sorted(item["path"] for item in python_draft["codeFiles"]) == sorted(
    name[len("code/"):] for name in python_entries if name.startswith("code/")), python_draft
request("DELETE", "/guided-module-drafts/" + imported_python["draftId"] + "?expectedRevision=1", OPERATOR, expected=204)
request("DELETE", code_source_url + "?expectedRevision=1", OPERATOR, expected=204)
request("POST", "/guided-module-drafts/import", GROUP_ONLY, dotnet_project, expected=403)
request("POST", "/guided-module-drafts/import", OPERATOR, {"not": "a zip"}, expected=415)
imported_code = request("POST", "/guided-module-drafts/import", OPERATOR, dotnet_project, expected=201)
assert imported_code["revision"] == 1 and imported_code["ignoredFiles"] == [], imported_code
code_url = "/guided-module-drafts/" + imported_code["draftId"]
code_draft = request("GET", code_url, OPERATOR)
assert code_draft["codeRuntime"] == "DotNet" and code_draft["rulesJson"] is None, code_draft
assert sorted(item["path"] for item in code_draft["codeFiles"]) == sorted(
    name[len("code/"):] for name in code_entries if name.startswith("code/") and not name.startswith("code/sdk/")), code_draft
listed_code = [item for item in request("GET", "/guided-module-drafts?limit=100", OPERATOR) if item["id"] == imported_code["draftId"]]
assert len(listed_code) == 1 and listed_code[0]["codeRuntime"] == "DotNet" and listed_code[0]["codeFiles"] is None, listed_code
request("GET", code_url, OTHER, expected=404)
# The rules editor and the rules submission refuse a code draft by name.
assert "GUIDED_DRAFT_IS_CODE" in json.dumps(request("POST", code_url + "/rules-submit", OPERATOR,
    {"expectedRevision":1,"cases":guided_cases}, expected=400))
broken_entries = dict(code_entries)
broken_entries[code_project_file.rsplit("/", 1)[0] + "/Broken.cs"] = b"this is not C#"
assert "MODULE_CODE_BUILD_FAILED" in json.dumps(request("POST", "/guided-module-drafts/import", OPERATOR,
    project_zip(broken_entries), expected=400))

request("POST", code_url + "/code-submit", OTHER, {"expectedRevision":1}, expected=404)
request("POST", code_url + "/code-submit", OPERATOR, {"expectedRevision":2}, expected=409)
code_receipt = request("POST", code_url + "/code-submit", OPERATOR, {"expectedRevision":1})
assert code_receipt["revision"] == 1 and len(code_receipt["packageSha256"]) == 64, code_receipt
code_review_url = code_url + "/submissions/1"
code_reviewed = request("GET", code_review_url, OTHER)
assert code_reviewed["packageSha256"] == code_receipt["packageSha256"] and code_reviewed["rulesJson"] is None
assert code_reviewed["codeFiles"] == code_draft["codeFiles"], code_reviewed
assert json.loads(code_reviewed["rulesEvidenceJson"]) == []

extra_entries = dict(code_entries)
extra_entries[code_project_file.rsplit("/", 1)[0] + "/Extra.cs"] = (
    "namespace " + code_namespace + ";\n\ninternal static class Extra\n{\n"
    "    public static decimal Twice(decimal value) => value * 2;\n}\n").encode()
extra_project = project_zip(extra_entries)
# Code in review waits for the reviewer, as rules do; a reviewer's request for changes opens the next revision.
assert "GUIDED_DRAFT_IN_REVIEW" in json.dumps(request("PUT", code_url + "/project?expectedRevision=1", OPERATOR,
    extra_project, expected=409))
request("POST", code_review_url + "/request-changes", OTHER, {"reason":"Add the helper."})
request("PUT", code_url + "/project?expectedRevision=1", GROUP_ONLY, extra_project, expected=403)
request("PUT", code_url + "/project?expectedRevision=1", OTHER, extra_project, expected=404)
request("PUT", code_url + "/project?expectedRevision=1", OPERATOR, {"not": "a zip"}, expected=415)
request("PUT", code_url + "/project?expectedRevision=7", OPERATOR, extra_project, expected=409)
rules_project = urllib.request.urlopen(urllib.request.Request(BASE_URL + "/api/v1" + guided_url + "/project",
    headers={"X-WSA-Test-Identity": OPERATOR}), timeout=20).read()
assert "MODULE_PROJECT_NOT_CODE" in json.dumps(request("PUT", code_url + "/project?expectedRevision=1", OPERATOR,
    rules_project, expected=400))
updated_code = request("PUT", code_url + "/project?expectedRevision=1", OPERATOR, extra_project)
assert updated_code["draftId"] == imported_code["draftId"] and updated_code["revision"] == 2, updated_code
assert any(item["path"] == "Extra.cs" for item in request("GET", code_url, OPERATOR)["codeFiles"])
second_code_receipt = request("POST", code_url + "/code-submit", OPERATOR, {"expectedRevision":2})
assert second_code_receipt["packageSha256"] != code_receipt["packageSha256"]
assert any(item["path"] == "Extra.cs" for item in request("GET", code_url + "/submissions/2", OTHER)["codeFiles"])
# A withdrawn revision is never submitted twice: submitting it again sends the unchanged code as the next revision.
request("POST", code_url + "/submissions/2/withdraw", OPERATOR)
third_code_receipt = request("POST", code_url + "/code-submit", OPERATOR, {"expectedRevision":2})
assert third_code_receipt["revision"] == 3 and request("GET", code_url, OPERATOR)["revision"] == 3, third_code_receipt
assert third_code_receipt["packageSha256"] == second_code_receipt["packageSha256"], third_code_receipt
request("POST", code_url + "/submissions/3/request-changes", OTHER, {"reason":"Journey complete."})

# Approval and request-changes are competing review decisions. Start both against a fresh PostgreSQL-backed
# submission; the serializable boundary must allow exactly one winner and return a conflict for the other.
race_manifest = dict(guided_manifest, moduleId="ci.guided-race-" + uuid.uuid4().hex,
    displayName="Concurrent guided review")
race_content = dict(guided_content, manifestJson=json.dumps(race_manifest))
race_draft = request("POST", "/guided-module-drafts", OPERATOR, race_content)
race_url = "/guided-module-drafts/" + race_draft["id"]
race_receipt = request("POST", race_url + "/rules-submit", OPERATOR,
    {"expectedRevision":1,"cases":guided_cases})
race_review_url = race_url + "/submissions/1"
race_approve = {"packageSha256":race_receipt["packageSha256"],"reason":"Concurrent approval"}
race_change = {"reason":"Concurrent change request"}

review_barrier = threading.Barrier(2)

def competing_review(action):
    review_barrier.wait(timeout=10)
    try:
        action()
        return 200
    except AssertionError as error:
        if "got 409" not in str(error):
            raise
        return 409

with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
    futures = [
        pool.submit(competing_review, lambda: request("POST", race_review_url + "/approve", body=race_approve)),
        pool.submit(competing_review, lambda: request("POST", race_review_url + "/request-changes", OTHER, race_change)),
    ]
    race_statuses = sorted(future.result() for future in futures)
assert race_statuses == [200, 409], race_statuses
race_decision = request("GET", race_review_url, OTHER)
assert race_decision["status"] in ("Approved", "ChangesRequested"), race_decision
assert request("GET", queue_url, OTHER) == []

# The author can take a pending revision back before any decision. Withdrawal is owner-only, closes that revision
# as history, unlocks editing, and needs a newly saved revision to submit again.
withdraw_manifest = dict(guided_manifest, moduleId="ci.guided-withdraw-" + uuid.uuid4().hex,
    displayName="Withdrawn guided review")
withdraw_content = dict(guided_content, manifestJson=json.dumps(withdraw_manifest))
withdraw_draft = request("POST", "/guided-module-drafts", OPERATOR, withdraw_content)
withdraw_url = "/guided-module-drafts/" + withdraw_draft["id"]
withdraw_submit = {"expectedRevision":1,"cases":guided_cases}
withdraw_receipt = request("POST", withdraw_url + "/rules-submit", OPERATOR, withdraw_submit)
withdraw_review_url = withdraw_url + "/submissions/1"
assert [(item["draftId"], item["revision"]) for item in request("GET", queue_url, OTHER)] == [(withdraw_draft["id"], 1)]
request("POST", withdraw_review_url + "/withdraw", GROUP_ONLY, expected=403)
request("POST", withdraw_review_url + "/withdraw", OTHER, expected=404)
request("POST", withdraw_url + "/submissions/2/withdraw", OPERATOR, expected=404)
withdrawn = request("POST", withdraw_review_url + "/withdraw", OPERATOR)
assert withdrawn["revision"] == 1 and withdrawn["status"] == "Withdrawn", withdrawn
assert withdrawn["reason"] is None and withdrawn["decidedAtUtc"], withdrawn
assert request("GET", queue_url, OTHER) == []
withdrawn_review = request("GET", withdraw_review_url, OTHER)
assert withdrawn_review["status"] == "Withdrawn" and withdrawn_review["packageSha256"] == withdraw_receipt["packageSha256"]
assert request("GET", withdraw_url, OPERATOR)["latestReview"]["status"] == "Withdrawn"
# A closed revision takes no further decision from either side, and cannot be submitted again as it is.
assert "GUIDED_SUBMISSION_NOT_PENDING" in json.dumps(
    request("POST", withdraw_review_url + "/withdraw", OPERATOR, expected=409))
request("POST", withdraw_review_url + "/request-changes", OTHER, {"reason":"Too late"}, expected=409)
request("POST", withdraw_review_url + "/approve", body={
    "packageSha256":withdraw_receipt["packageSha256"],"reason":"Withdrawn review must not approve"}, expected=409)
assert "GUIDED_DRAFT_ALREADY_SUBMITTED" in json.dumps(
    request("POST", withdraw_url + "/rules-submit", OPERATOR, withdraw_submit, expected=409))
# Saving unchanged content makes revision 2, which can be submitted and approved; the withdrawn revision stays history.
assert request("PUT", withdraw_url, OPERATOR, dict(withdraw_content, expectedRevision=1))["revision"] == 2
withdraw_resubmit = request("POST", withdraw_url + "/rules-submit", OPERATOR, dict(withdraw_submit, expectedRevision=2))
assert withdraw_resubmit["revision"] == 2, withdraw_resubmit
withdraw_second_url = withdraw_url + "/submissions/2"
assert request("GET", withdraw_second_url, OTHER)["status"] == "InReview"
assert request("POST", withdraw_second_url + "/approve", body={"packageSha256":withdraw_resubmit["packageSha256"],
    "reason":"Verified resubmission after withdrawal"})["isEnabled"]
request("POST", withdraw_second_url + "/withdraw", OPERATOR, expected=409)
assert request("GET", withdraw_review_url, OTHER)["status"] == "Withdrawn"
assert request("GET", queue_url, OTHER) == []

# Withdrawal and approval compete like the reviewer decisions: exactly one wins.
withdraw_race_manifest = dict(guided_manifest, moduleId="ci.guided-withdraw-race-" + uuid.uuid4().hex,
    displayName="Concurrent guided withdrawal")
withdraw_race_draft = request("POST", "/guided-module-drafts", OPERATOR,
    dict(guided_content, manifestJson=json.dumps(withdraw_race_manifest)))
withdraw_race_url = "/guided-module-drafts/" + withdraw_race_draft["id"]
withdraw_race_receipt = request("POST", withdraw_race_url + "/rules-submit", OPERATOR, withdraw_submit)
withdraw_race_review_url = withdraw_race_url + "/submissions/1"
review_barrier = threading.Barrier(2)
with concurrent.futures.ThreadPoolExecutor(max_workers=2) as pool:
    futures = [
        pool.submit(competing_review, lambda: request("POST", withdraw_race_review_url + "/approve", body={
            "packageSha256":withdraw_race_receipt["packageSha256"],"reason":"Concurrent approval"})),
        pool.submit(competing_review, lambda: request("POST", withdraw_race_review_url + "/withdraw", OPERATOR)),
    ]
    withdraw_race_statuses = sorted(future.result() for future in futures)
assert withdraw_race_statuses == [200, 409], withdraw_race_statuses
assert request("GET", withdraw_race_review_url, OTHER)["status"] in ("Approved", "Withdrawn")
assert request("GET", queue_url, OTHER) == []
retire(other["userId"], review_grant)
request("GET", queue_url, OTHER, expected=403)
request("GET", review_url, OTHER, expected=403)
retire(operator["userId"], author_grant)
request("GET", guided_url, OPERATOR, expected=403)
retire(other["userId"], other_author_grant)

# Upload never grants trust or changes an installed version's immutable bytes.
package_manifest = json.loads((Path(__file__).resolve().parents[2] / "modules/authoring/python/manifest.json").read_text())
package_manifest["moduleId"] = "ci.upload-" + uuid.uuid4().hex

def module_package(payload):
    stream = io.BytesIO()
    with zipfile.ZipFile(stream, "w") as archive:
        archive.writestr("manifest.json", json.dumps(package_manifest))
        archive.writestr("payload/well_input_check.py", payload)
    return stream.getvalue()

package_bytes = module_package("raise AssertionError('upload must not execute code')")
for identity, status in [(None, 401), (OPERATOR, 403)]:
    request("POST", "/logic-modules/packages", identity, package_bytes, expected=status)
writer = role("Package author", ["logic.manage", "assets.read"])
for scope in ("ExactAssets", "AllAssets"):
    assignment = grant(operator["userId"], writer, scope, [first["id"]] if scope == "ExactAssets" else [])
    request("POST", "/logic-modules/packages", OPERATOR, package_bytes, expected=403)
    retire(operator["userId"], assignment)
assignment = grant(operator["userId"], writer, "DeploymentWide")
uploaded = request("POST", "/logic-modules/packages", OPERATOR, package_bytes, expected=201)
assert uploaded["packageSha256"] == hashlib.sha256(package_bytes).hexdigest()
assert uploaded["trustStatus"] == "Untrusted" and uploaded["isEnabled"] is False
assert request("POST", "/logic-modules/packages", OPERATOR, package_bytes, expected=201)["id"] == uploaded["id"]
request("POST", "/logic-modules/packages", OPERATOR, module_package("different bytes"), expected=409)
request("POST", "/logic-modules/packages", OPERATOR, b"not a zip", expected=400)
request("POST", "/logic-modules/packages", OPERATOR, package_bytes, expected=415, extra_headers={"Content-Type": "text/plain"})
request("POST", "/logic-modules/packages", OPERATOR, b"x" * (16 * 1024 * 1024 + 1), expected=400)
module_path = "/logic-modules/" + uploaded["moduleId"] + "/" + uploaded["version"]
assert request("POST", module_path + "/approve", body={"reason": "Reviewed offline fixture"})["isEnabled"] is True
assert request("POST", "/logic-modules/packages", OPERATOR, package_bytes, expected=201)["isEnabled"] is True
request("POST", module_path + "/retire", body={"reason": "Fixture finished"})
assert request("POST", "/logic-modules/packages", OPERATOR, package_bytes, expected=201)["isEnabled"] is False
request("GET", "/logic-modules/packages/" + uploaded["packageSha256"], expected=404)
assert "content" not in request("GET", module_path)
retire(operator["userId"], assignment)
request("POST", "/logic-modules/packages", OPERATOR, package_bytes, expected=403)

# A custom role named like an administrator, or carrying security.manage,
# cannot cross the protected system-administrator boundary.
custom_admin = role("Customer Admin", ["security.manage"])
custom_assignment = grant(other["userId"], custom_admin, "DeploymentWide")
assert "security.manage" not in request("GET", "/security/me", OTHER)["permissions"]
request("GET", "/security/users", OTHER, expected=403)
request("POST", "/security/roles", OTHER, {"name": "Denied", "description": "", "permissions": []}, expected=403)
retire(other["userId"], custom_assignment)

# An unsupported directory cannot author arbitrary group identities. TestHeader cannot
# supply membership. Group inheritance with existing grants is covered in persistence tests.
sid = "S-1-5-21-771-992-553-4001"
system_admin = next(item for item in request("GET", "/security/roles?limit=500") if item["key"] == "admin")
grant(sid, system_admin, "DeploymentWide", group=True, expected=400)
grant(sid, reader, "ExactAssets", [second["id"]], group=True, expected=400)
spoofed = {"X-WSA-Test-Groups": sid, "X-WSA-Test-Roles": "Admin"}
assert request("GET", "/security/me", GROUP_ONLY, extra_headers=spoofed)["permissions"] == []
request("GET", "/assets", GROUP_ONLY, expected=403, extra_headers=spoofed)
request("GET", "/security/users", GROUP_ONLY, expected=403, extra_headers=spoofed)
assert len(request("GET", "/security/directories/windows-ad/group-grants?groupId=" + sid)) == 0

# Administration refuses self elevation, invalid scopes and stale role reviews.
grant(admin["userId"], reader, "ExactAssets", [first["id"]], expected=403)
for scope in ["Unknown", "0", "1"]:
    grant(other["userId"], reader, scope, [first["id"]], expected=400)
grant(other["userId"], reader, "ExactAssets", expected=400)
stale = role("Stale review", ["assets.read"])
request("PUT", "/security/roles/" + stale["roleId"], body={"expectedRevision": stale["revision"],
    "name": stale["name"], "description": "Changed review", "permissions": stale["permissions"], "isActive": True})
grant(other["userId"], stale, "ExactAssets", [first["id"]], expected=409)
retire(operator["userId"], write_grant)
assert "assets.manage" not in request("GET", "/security/me", OPERATOR)["permissions"]
asset("Revoked write", first["id"], OPERATOR, expected=403)
assert {item["id"] for item in request("GET", "/assets", OPERATOR)} == {first["id"], second["id"]}
retire(operator["userId"], read_grant)
request("GET", "/assets", OPERATOR, expected=403)
assert request("GET", "/security/me", OPERATOR)["permissions"] == []
# Platform status: detail is for people who administer connections or security; the overall state is for everyone.
request("GET", "/system/info", OPERATOR, expected=403)
request("GET", "/system/info", None, expected=401)
info = request("GET", "/system/info")
assert info["components"] and all(item["name"] and item["version"] for item in info["components"]), info
health = request("GET", "/system/health", OPERATOR)
assert set(health) == {"status", "componentCount", "unhealthyCount"} and health["componentCount"] == len(info["components"]), health
request("GET", "/system/health", None, expected=401)
# Connections: engineers manage them, operators cannot even list them, and the Gateway judges the settings.
request("GET", "/connections", OPERATOR, expected=403)
request("GET", "/connections", None, expected=401)
request("POST", "/connections", OPERATOR, {"name": "Denied", "adapterKey": "simulator", "settings": {}}, expected=403)
# Read-only Operations metadata has the same permission boundary and exposes no discovery/control inventory.
request("GET", "/connections/adapter-operations", OPERATOR, expected=403)
request("GET", "/connections/adapter-operations", None, expected=401)
profiles = request("GET", "/connections/adapter-operations")
assert {item["adapterKey"] for item in profiles} == {"simulator", "foresite", "petrovisor", "cygnet", *TEST_ADAPTERS}, profiles
# The adapter file behind the Adapters page has the same boundary, and exists exactly for the adapters modules are written for.
request("GET", "/connections/adapters/foresite/adapter-file", OPERATOR, expected=403)
request("GET", "/connections/adapters/foresite/adapter-file", None, expected=401)
for profile in profiles:
    assert {"EXECUTION_INPUT_HISTORY_EMPTY"} <= {failure["code"] for failure in profile["readFailures"] if failure["platform"]}, profile
    if profile["authorable"]:
        stub = request("GET", f"/connections/adapters/{profile['adapterKey']}/adapter-file")
        assert stub["adapter"]["key"] == profile["adapterKey"], stub
        assert stub["adapter"]["descriptionVersion"] == profile["descriptionVersion"], (stub["adapter"], profile["descriptionVersion"])
    else:
        request("GET", f"/connections/adapters/{profile['adapterKey']}/adapter-file", expected=404)
for profile in profiles:
    operation_keys = {operation["key"] for operation in profile["operations"]}
    for capability in profile["capabilities"]:
        assert capability["contractVersion"].startswith("1.") and capability["operationKeys"], capability
        assert set(capability["operationKeys"]).issubset(operation_keys), capability
    if profile["adapterKey"] == "foresite":
        assert [capability["displayName"] for capability in profile["capabilities"]] == ["Surveillance data", "Daily values", "Well configuration data", "Well test", "Configured setpoints", "Alarms", "Card data"], profile
    assert ("configuration.saved-setpoints" in operation_keys) == (profile["adapterKey"] == "foresite"), profile
    assert ("alarms.active-well" in operation_keys) == (profile["adapterKey"] == "foresite"), profile
    assert ("well-test.latest-reported" in operation_keys) == (profile["adapterKey"] == "foresite"), profile
    for operation in profile["operations"]:
        assert operation["documentation"]["invocation"] and operation["documentation"]["executionBoundary"], operation
        assert isinstance(json.loads(operation["documentation"]["requestExampleJson"]), dict), operation
        assert isinstance(json.loads(operation["documentation"]["responseExampleJson"]), dict), operation
        assert operation["effect"] == "ReadOnly" and operation["capability"] in ("CurrentData", "HistoricalData", "Alarms", "Calculation", "ConfigurationData", "ExtensionRead"), operation
        assert operation["request"]["id"] and operation["response"]["id"] and operation["limits"]["maximumQuantities"] == 1, operation
    # Authoring guidance comes from each adapter's own description: its asset types, how each is classified, and which
    # classes each read applies to. An operation never names a class its adapter does not declare.
    # An adapter with no reads (PetroVisor today, discovery only) has no asset types to author against.
    assert (bool(profile["assetTypes"]) or not profile["operations"]) and all(
        item["resourceKind"] and item["singular"] and item["plural"] for item in profile["assetTypes"]), profile
    declared = {entry["key"] for item in profile["assetTypes"] if item["classification"] for entry in item["classification"]["classes"]}
    for operation in profile["operations"]:
        assert operation.get("appliesTo") is None or (operation["appliesTo"] and set(operation["appliesTo"]) <= declared), operation
    if profile["adapterKey"] == "foresite":
        well = next(item for item in profile["assetTypes"] if item["resourceKind"] == "foresite.well")
        assert well["classification"]["attributeKey"] == "wellType" and well["classification"]["label"] == "Well type", well
        assert any(operation.get("appliesTo") for operation in profile["operations"]), profile
    elif profile["adapterKey"] not in TEST_ADAPTERS:
        assert not declared and all(operation.get("appliesTo") is None for operation in profile["operations"]), profile
request("GET", "/connections/" + str(uuid.uuid4()) + "/operations", expected=404)
adapters = request("GET", "/connections/adapters")
assert [item["key"] for item in adapters] == ["simulator", "foresite", "petrovisor", "cygnet", *TEST_ADAPTERS], adapters
# CygNet is addressed by domain and site.service, not by a URL; every other adapter is reached at a base URL.
assert all(item["fields"][0]["key"] == "baseUrl" and item["fields"][0]["kind"] == "Url" for item in adapters if item["key"] not in ("cygnet", *TEST_ADAPTERS)), adapters
assert [field["key"] for field in next(item for item in adapters if item["key"] == "cygnet")["fields"]] == ["domain", "siteService", "facilityFilter", "pointMap"], adapters
# Every signed-in person may read the providers' names, which are each adapter's own: a screen that holds only a key
# (a draft's provider, a reading's source) shows "ForeSite", never "foresite".
request("GET", "/adapter-names", None, expected=401)
names = request("GET", "/adapter-names", OPERATOR)
assert {item["adapterKey"]: item["displayName"] for item in names} == {item["key"]: item["displayName"] for item in adapters}, names
assert {"foresite": "ForeSite", "cygnet": "CygNet"}.items() <= {item["adapterKey"]: item["displayName"] for item in names}.items(), names
conn_name = "CI simulator " + uuid.uuid4().hex[:8]
request("POST", "/connections", body={"name": conn_name, "adapterKey": "simulator", "settings": {"baseUrl": "ftp://x"}}, expected=400)
request("POST", "/connections", body={"name": conn_name, "adapterKey": "nothing", "settings": {}}, expected=400)
request("POST", "/connections", body={"name": "   ", "adapterKey": "simulator", "settings": {"baseUrl": "http://127.0.0.1:5091"}}, expected=400)
created = request("POST", "/connections", body={"name": conn_name, "adapterKey": "simulator",
    "settings": {"baseUrl": "http://127.0.0.1:5091"}}, expected=201)
assert created["revision"] == 1 and created["isEnabled"] and created["lastTest"] is None, created
assert created["hasImports"] is False, created
request("GET", "/connections/" + created["id"] + "/operations", OPERATOR, expected=403)
request("GET", "/connections/" + created["id"] + "/operations", None, expected=401)
readiness = request("GET", "/connections/" + created["id"] + "/operations")
assert readiness["connectionId"] == created["id"] and readiness["connectionRevision"] == 1 and readiness["adapterKey"] == "simulator", readiness
assert "settings" not in readiness and "assets" not in readiness, readiness

request("POST", "/connections", body={"name": conn_name.lower(), "adapterKey": "simulator",
    "settings": {"baseUrl": "http://127.0.0.1:5091"}}, expected=409)
tested = request("POST", "/connections/" + created["id"] + "/test")
assert tested["lastTest"]["outcome"] == "Healthy" and tested["lastTestIsCurrent"], tested
assert tested["lastTest"]["actingAs"], tested
edited = request("PUT", "/connections/" + created["id"], body={"expectedRevision": 1, "name": conn_name,
    "settings": {"baseUrl": "http://127.0.0.1:5091/"}})
assert edited["revision"] == 2 and edited["lastTestIsCurrent"] is False, edited
request("PUT", "/connections/" + created["id"], body={"expectedRevision": 1, "name": conn_name,
    "settings": {"baseUrl": "http://127.0.0.1:5091"}}, expected=409)
off = request("PUT", "/connections/" + created["id"] + "/enabled", body={"expectedRevision": 2, "enabled": False})
assert off["isEnabled"] is False and off["revision"] == 3, off
request("POST", "/connections/" + created["id"] + "/test", expected=409)
request("PUT", "/connections/" + created["id"] + "/enabled", body={"expectedRevision": 3, "enabled": True})
broken = request("POST", "/connections", body={"name": conn_name + " down", "adapterKey": "simulator",
    "settings": {"baseUrl": "http://127.0.0.1:9"}}, expected=201)
assert request("POST", "/connections/" + broken["id"] + "/test")["lastTest"]["outcome"] == "Unreachable"
# ForeSite: the simulator answers at its address but is not ForeSite, and a closed port is unreachable.
not_foresite = request("POST", "/connections", body={"name": conn_name + " not foresite", "adapterKey": "foresite",
    "settings": {"baseUrl": "http://127.0.0.1:5091"}}, expected=201)
checked = request("POST", "/connections/" + not_foresite["id"] + "/test")["lastTest"]
assert checked["outcome"] == "NeedsAttention" and "does not look like ForeSite" in checked["message"], checked
down = request("POST", "/connections", body={"name": conn_name + " foresite down", "adapterKey": "foresite",
    "settings": {"baseUrl": "http://127.0.0.1:9"}}, expected=201)
assert request("POST", "/connections/" + down["id"] + "/test")["lastTest"]["outcome"] == "Unreachable"
# PetroVisor: with no sign-in set up on the Gateway, a test says so and discovery is incomplete, never an empty list.
pv = request("POST", "/connections", body={"name": conn_name + " petrovisor", "adapterKey": "petrovisor",
    "settings": {"baseUrl": "https://petrovisor.invalid/discovery", "workspace": "Production"}}, expected=201)
pv_test = request("POST", "/connections/" + pv["id"] + "/test")["lastTest"]
assert pv_test["outcome"] == "NeedsAttention" and "no PetroVisor sign-in" in pv_test["message"], pv_test
pv_find = request("POST", "/connections/" + pv["id"] + "/discover")
assert pv_find["complete"] is False and pv_find["items"] == [] and pv_find["warnings"], pv_find
request("DELETE", "/connections/" + pv["id"], expected=204)
# Find: the simulator's ForeSite-shaped stand-in is served under /foresite, and discovery reads it as the Gateway's account.
stand_in = request("POST", "/connections", body={"name": conn_name + " foresite stand-in", "adapterKey": "foresite",
    "settings": {"baseUrl": "http://127.0.0.1:5091/foresite"}}, expected=201)
assert stand_in["hasImports"] is False, stand_in
found = request("POST", "/connections/" + stand_in["id"] + "/discover")
assert found["complete"] is True and found["warnings"] == [] and found["actingAs"], found
assert sorted(item["displayName"] for item in found["items"]) == ["Alpha 1", "Alpha 2", "Bravo 1"], found
alpha = next(item for item in found["items"] if item["externalId"] == "102")
assert alpha["kind"] == "foresite.well" and alpha["metadata"]["assetName"] == "North Field", alpha
assert alpha["metadata"]["wellType"] == "ESP" and alpha["metadata"]["deviceType"] == "ESP", alpha
assert alpha["metadata"]["field"] == "Alpha" and alpha["metadata"]["lease"] == "L-1", alpha
# What was found is kept briefly: totals, counts per grouping fact and a sample, then searching and scoping within it.
assert found["totalCount"] == 3 and found["snapshotId"] and found["expiresAtUtc"], found
assert [facet["key"] for facet in found["facets"]] == ["assetName", "wellType", "deviceType", "field", "lease"], found["facets"]
field_facet = next(facet for facet in found["facets"] if facet["key"] == "field")
assert sum(value["count"] for value in field_facet["values"]) == 3 and not field_facet["hasMore"], field_facet
search_url = "/connections/" + stand_in["id"] + "/discover/search"
snapshot = found["snapshotId"]
by_word = request("POST", search_url, body={"snapshotId": snapshot, "query": "alpha"})
assert by_word["matchCount"] == 2 and sorted(item["displayName"] for item in by_word["items"]) == ["Alpha 1", "Alpha 2"], by_word
by_fact = request("POST", search_url, body={"snapshotId": snapshot, "facets": {"assetName": ["South Field"]}})
assert by_fact["matchCount"] == 1 and by_fact["items"][0]["displayName"] == "Bravo 1", by_fact
assert request("POST", search_url, body={"snapshotId": snapshot})["matchCount"] == 3
request("POST", search_url, body={"snapshotId": snapshot, "facets": {"nonsense": ["x"]}}, expected=400)
request("POST", search_url, body={"snapshotId": str(uuid.uuid4())}, expected=409)
request("POST", search_url, OPERATOR, {"snapshotId": snapshot}, expected=403)
# Stable pages cover the same full snapshot; malformed page requests fail rather than broaden scope.
paged = [request("POST", search_url, body={"snapshotId": snapshot, "offset": offset, "limit": 1}) for offset in range(3)]
assert [page["items"][0]["externalId"] for page in paged] == ["101", "102", "103"], paged
assert all(page["matchCount"] == 3 for page in paged)
request("POST", search_url, body={"snapshotId": snapshot, "offset": -1, "limit": 100}, expected=400)
request("POST", search_url, body={"snapshotId": snapshot, "limit": 1001}, expected=400)
assert found["sourceAssetCount"] == 2 and next(f for f in found["facets"] if f["key"] == "deviceType")["knownCount"] == 3
# A wrong address is an incomplete answer with a reason, never an empty "complete" list.
lost = request("POST", "/connections/" + not_foresite["id"] + "/discover")
assert lost["complete"] is False and lost["items"] == [] and lost["warnings"], lost
down_find = request("POST", "/connections/" + down["id"] + "/discover")
assert down_find["complete"] is False and down_find["items"] == [], down_find
# Only managers may look, the simulator lists its wells, and a disabled connection refuses.
request("POST", "/connections/" + stand_in["id"] + "/discover", OPERATOR, expected=403)
sim_find = request("POST", "/connections/" + created["id"] + "/discover")
assert sim_find["complete"] is True and [i["externalId"] for i in sim_find["items"]] == ["WELL-101", "WELL-102", "WELL-103", "WELL-104"], sim_find
# Plan: the same discovery grouped as asked, with a fingerprint that identifies exactly this plan. Nothing is saved.
plan_url = "/connections/" + stand_in["id"] + "/import/preview"
preview = request("POST", plan_url, body={"levels": ["assetName", "wellType"]})
assert preview["objectCount"] == 3 and preview["groupCount"] == 5 and preview["fallbackObjectCount"] == 0, preview
assert preview["levels"] == ["assetName", "wellType"] and preview["rootObjectCount"] == 0, preview
assert [(g["name"], g["objectCount"]) for g in preview["groups"]] == [("North Field", 2), ("South Field", 1)], preview
assert [c["name"] for c in preview["groups"][0]["children"]] == ["ESP", "RRL"], preview
assert preview["groups"][1]["children"][0]["sampleNames"] == ["Bravo 1"], preview
assert set(preview["typesToCreate"]) <= {"well", "group"}, preview
assert not (preview["conflicts"] and preview["canImport"]), preview
assert preview["actingAs"], preview
assert request("POST", plan_url, body={"levels": ["assetName", "wellType"]})["fingerprint"] == preview["fingerprint"]
assert request("POST", plan_url, body={"levels": ["assetName"]})["fingerprint"] != preview["fingerprint"]
# The same review can be made of a chosen part of what was found, from the kept list rather than a fresh look.
scoped = request("POST", plan_url, body={"levels": ["assetName"], "snapshotId": snapshot,
    "facets": {"assetName": ["South Field"]}})
assert scoped["objectCount"] == 1 and scoped["groupCount"] == 1 and scoped["groups"][0]["name"] == "South Field", scoped
explicit_objects = [{"kind": "foresite.well", "externalId": "101"}, {"kind": "foresite.well", "externalId": "103"}]
explicit = request("POST", plan_url, body={"levels": [], "snapshotId": snapshot, "objects": explicit_objects})
assert explicit["objectCount"] == 2 and explicit["rootObjectCount"] == 2, explicit
assert request("POST", plan_url, body={"levels": [], "snapshotId": snapshot, "objects": []})["objectCount"] == 0
for invalid_objects in [explicit_objects + [explicit_objects[0]], [{"kind": "foreign.kind", "externalId": "101"}],
                        [{"kind": "foresite.well", "externalId": "999"}], [None]]:
    request("POST", plan_url, body={"levels": [], "snapshotId": snapshot, "objects": invalid_objects}, expected=400)
request("POST", plan_url, body={"levels": [], "snapshotId": snapshot, "objects": explicit_objects, "query": "Alpha"}, expected=400)
whole = request("POST", plan_url, body={"levels": ["assetName", "wellType"], "snapshotId": snapshot})
assert whole["fingerprint"] == preview["fingerprint"] and whole["objectCount"] == 3, whole
request("POST", plan_url, body={"levels": [], "snapshotId": str(uuid.uuid4())}, expected=409)
request("POST", "/connections/" + stand_in["id"] + "/import", body={"levels": [], "snapshotId": str(uuid.uuid4()),
    "expectedFingerprint": scoped["fingerprint"]}, expected=409)
flat = request("POST", plan_url, body={})
assert flat["groups"] == [] and flat["rootObjectCount"] == 3 and flat["groupCount"] == 0, flat
request("POST", plan_url, body={"levels": ["nonsense"]}, expected=400)
request("POST", plan_url, body={"levels": ["field", "field"]}, expected=400)
request("POST", plan_url, OPERATOR, {"levels": []}, expected=403)
request("POST", "/connections/" + not_foresite["id"] + "/import/preview", body={"levels": []}, expected=409)
# Import: only the reviewed plan is applied, repeating it adds nothing, and the connection can no longer be deleted.
import_url = "/connections/" + stand_in["id"] + "/import"
levels = ["assetName", "wellType"]
request("POST", import_url, body={"levels": levels, "expectedFingerprint": "not-the-reviewed-plan"}, expected=409)
request("POST", import_url, OPERATOR, {"levels": levels, "expectedFingerprint": preview["fingerprint"]}, expected=403)
imported = request("POST", import_url, body={"levels": levels, "expectedFingerprint": preview["fingerprint"],
    "snapshotId": snapshot, "objects": [{"kind": item["kind"], "externalId": item["externalId"]} for item in found["items"]]})
assert imported["wellsCreated"] == 3 and imported["groupsCreated"] + imported["groupsReused"] == 5, imported
assert imported["alreadyImported"] == 0 and set(imported["typesCreated"]) <= {"well", "group"}, imported
names = {item["name"] for item in request("GET", "/assets?limit=500")}
assert {"North Field", "South Field", "ESP", "RRL", "Alpha 1", "Alpha 2", "Bravo 1"} <= names, names
again = request("POST", plan_url, body={"levels": levels})
assert again["objectCount"] == 0 and again["alreadyImported"] == 3 and again["groupCount"] == 0, again
repeat = request("POST", import_url, body={"levels": levels, "expectedFingerprint": again["fingerprint"]})
assert repeat["wellsCreated"] == 0 and repeat["groupsCreated"] == 0 and repeat["alreadyImported"] == 3, repeat
# Manual source checks persist diagnostics without changing imported identities or accepting source facts.
source_check_url = "/connections/" + stand_in["id"] + "/source-checks"
source_review_url = "/connections/" + stand_in["id"] + "/source-changes"
request("POST", source_check_url, OPERATOR, expected=403)
request("GET", source_review_url, OPERATOR, expected=403)
source_checked = request("POST", source_check_url)
assert source_checked["status"] == "Complete" and source_checked["found"] == 3 and source_checked["changed"] == 0, source_checked
assert source_checked["sourceScopeCount"] == 3 and source_checked["sourceScopeFingerprint"], source_checked
source_reviewed = request("GET", source_review_url + "?offset=0&limit=25")
assert source_reviewed["total"] == 0 and source_reviewed["latestCheck"]["id"] == source_checked["id"], source_reviewed
assert source_reviewed["lastSuccessfulCheck"]["id"] == source_checked["id"], source_reviewed
# Mutate the simulator through its test API and observe through Server -> Gateway -> scoped ForeSite calls.
def foresite_scenario(name):
    message = urllib.request.Request("http://127.0.0.1:5091/api/sim/v1/scenarios/reset",
        data=json.dumps({"scenario": name}).encode(), headers={"Content-Type": "application/json"}, method="POST")
    with urllib.request.urlopen(message, timeout=20) as response:
        assert response.status == 204

try:
    foresite_scenario("foresite-well-type-change")
    source_changed = request("POST", source_check_url)
    assert source_changed["changed"] == 1, source_changed
    changes = request("GET", source_review_url)
    assert changes["total"] == 1 and changes["items"][0]["externalId"] == "102", changes
    assert any(d["field"] == "wellType" and d["accepted"] == "ESP" and d["observed"] == "RRL"
        for d in changes["items"][0]["evidence"]["differences"]), changes
    request("POST", source_check_url)
    assert request("GET", source_review_url)["total"] == 1
    foresite_scenario("foresite-device-change")
    assert request("POST", source_check_url)["changed"] == 1
    device_changes = request("GET", source_review_url)
    assert device_changes["total"] == 2 and any(d["field"] == "deviceType" and d["observed"] == "Replacement"
        for change in device_changes["items"] for d in change["evidence"]["differences"]), device_changes
    foresite_scenario("foresite-device-unavailable")
    device_failed = request("POST", source_check_url)
    assert device_failed["status"] == "Complete" and device_failed["comparisonUnavailable"] > 0 and device_failed["unavailableFields"] == ["deviceType"], device_failed
    assert request("GET", source_review_url)["total"] == 2
    foresite_scenario("foresite-well-not-returned")
    assert request("POST", source_check_url)["notReturned"] == 1
    assert request("GET", source_review_url)["total"] == 3
    foresite_scenario("foresite-inventory-unavailable")
    assert request("POST", source_check_url)["status"] == "Partial"
    assert request("GET", source_review_url)["total"] == 3
finally:
    foresite_scenario("rod-pump-normal")
assert request("POST", source_check_url)["changed"] == 0
assert request("GET", source_review_url)["total"] == 3, "source reversion erased durable findings"
# A saved recipe is reported by discovery and cannot be replaced, even through direct API calls.
recipe_discovery = request("POST", "/connections/" + stand_in["id"] + "/discover")
assert recipe_discovery["hierarchy"] == {"status": "Saved", "levels": levels}, recipe_discovery
wrong_recipe = request("POST", plan_url, body={"levels": []})
assert not wrong_recipe["canImport"] and wrong_recipe["conflicts"], wrong_recipe
request("POST", import_url, body={"levels": [], "expectedFingerprint": wrong_recipe["fingerprint"]}, expected=409)
# Once Assets were imported the connection cannot be pointed at another system, but can still be renamed.
current = request("GET", "/connections/" + stand_in["id"])
assert current["hasImports"] is True, current
listed = {item["id"]: item for item in request("GET", "/connections")}
assert listed[stand_in["id"]]["hasImports"] is True and listed[created["id"]]["hasImports"] is False, listed
request("PUT", "/connections/" + stand_in["id"], body={"expectedRevision": current["revision"], "name": current["name"],
    "settings": {"baseUrl": "http://127.0.0.1:5091/other"}}, expected=409)
renamed = request("PUT", "/connections/" + stand_in["id"], body={"expectedRevision": current["revision"],
    "name": conn_name + " renamed stand-in", "settings": {"baseUrl": "http://127.0.0.1:5091/foresite"}})
assert renamed["revision"] == current["revision"] + 1 and renamed["name"].endswith("renamed stand-in"), renamed
assert renamed["hasImports"] is True, renamed
request("POST", plan_url, body={"levels": levels, "snapshotId": recipe_discovery["snapshotId"]}, expected=409)

# Ownership: what a connection imported belongs to it alone. A second connection to the same system gets its own
# Assets and its own Groups, even when every name is the same; nothing is shared or merged.
before = request("GET", "/assets?limit=500")
mine = {item["id"]: item for item in before if item.get("ownerConnectionId") == stand_in["id"]}
assert {item["name"] for item in mine.values()} >= {"North Field", "South Field", "ESP", "RRL", "Alpha 1", "Alpha 2", "Bravo 1"}, mine
assert all(item.get("ownerConnectionId") for item in mine.values()), mine
twin = request("POST", "/connections", body={"name": conn_name + " foresite twin", "adapterKey": "foresite",
    "settings": {"baseUrl": "http://127.0.0.1:5091/foresite"}}, expected=201)
twin_plan = request("POST", "/connections/" + twin["id"] + "/import/preview", body={"levels": levels})
assert twin_plan["objectCount"] == 3 and twin_plan["alreadyImported"] == 0, twin_plan
twin_done = request("POST", "/connections/" + twin["id"] + "/import", body={"levels": levels, "expectedFingerprint": twin_plan["fingerprint"]})
assert twin_done["wellsCreated"] == 3 and twin_done["groupsCreated"] == 5 and twin_done["groupsReused"] == 0, twin_done
after = request("GET", "/assets?limit=500")
for name in ["Alpha 1", "North Field", "ESP"]:
    owners = sorted(item["ownerConnectionId"] for item in after if item["name"] == name and item.get("ownerConnectionId"))
    assert owners == sorted([stand_in["id"], twin["id"]]), (name, owners)
assert {item["id"] for item in after if item.get("ownerConnectionId") == stand_in["id"]} == set(mine), "the first connection's Assets changed"
request("DELETE", "/connections/" + twin["id"], expected=409)
# Creating beneath a connection's Group keeps that owner; a root Asset stays standalone.
well_type = next(item for item in request("GET", "/asset-types") if item["key"] == "well")
north = next(item for item in after if item["name"] == "North Field" and item.get("ownerConnectionId") == stand_in["id"])
inside = request("POST", "/assets", body={"assetTypeId": well_type["id"], "name": "Added by hand", "parentAssetId": north["id"],
    "attributeValuesJson": "{}"}, expected=201)
assert inside["ownerConnectionId"] == stand_in["id"], inside
alone = request("POST", "/assets", body={"assetTypeId": well_type["id"], "name": "Standalone by hand", "parentAssetId": None,
    "attributeValuesJson": "{}"}, expected=201)
assert alone.get("ownerConnectionId") is None, alone
# The top level of the hierarchy is the owners: each connection (with its name) and the standalone Assets.
owners = request("GET", "/assets/owners")
by_owner = {item["connectionId"]: item for item in owners}
assert stand_in["id"] in by_owner and twin["id"] in by_owner and None in by_owner, owners
assert by_owner[stand_in["id"]]["connectionName"].endswith("renamed stand-in") and by_owner[twin["id"]]["connectionName"].endswith("foresite twin"), owners
assert by_owner[twin["id"]]["topLevelCount"] == 2 and by_owner[twin["id"]]["assetCount"] == 8, by_owner[twin["id"]]
assert by_owner[None]["connectionName"] is None and by_owner[None]["topLevelCount"] >= 1, by_owner[None]
assert owners[-1]["connectionId"] is None, "standalone is listed last"
tops = request("GET", "/assets/children?ownerConnectionId=" + twin["id"])
assert sorted(item["name"] for item in tops) == ["North Field", "South Field"] and all(item["ownerConnectionId"] == twin["id"] for item in tops), tops
alone_tops = request("GET", "/assets/children?standalone=true")
assert "Standalone by hand" in {item["name"] for item in alone_tops} and not any(item["ownerConnectionId"] for item in alone_tops), alone_tops
request("GET", "/assets/children?ownerConnectionId=" + twin["id"] + "&standalone=true", expected=400)
assert request("GET", "/assets/children?ownerConnectionId=" + str(uuid.uuid4())) == []
# A fixed Connection scope applies to every level and to search BEFORE pagination.
# Matching names imported through two Connections must never mix in the selection browser.
for connection in [stand_in, twin]:
    scoped_query = "/assets/search?q=Alpha&ownerConnectionId=" + connection["id"]
    hits = request("GET", scoped_query)
    assert sorted(item["name"] for item in hits) == ["Alpha 1", "Alpha 2"], hits
    assert all(item["ownerConnectionId"] == connection["id"] for item in hits), hits
    for offset, hit in enumerate(hits):
        page = request("GET", scoped_query + "&limit=1&offset=" + str(offset))
        assert [item["id"] for item in page] == [hit["id"]], (page, hits)
    assert request("GET", scoped_query + "&limit=1&offset=2") == []
    assert all(len(item["path"]) == 2 for item in hits), hits
    # Owner scope is intersected with the existing type filter.
    assert request("GET", "/assets/search?q=Field&assetTypeId=" + well_type["id"] + "&ownerConnectionId=" + connection["id"]) == []

unscoped_hits = request("GET", "/assets/search?q=Alpha")
assert {item["ownerConnectionId"] for item in unscoped_hits} == {stand_in["id"], twin["id"]}, unscoped_hits
assert len(unscoped_hits) == 4, unscoped_hits
assert request("GET", "/assets/search?q=Alpha&standalone=true") == []
standalone_hits = request("GET", "/assets/search?q=Standalone%20by%20hand&standalone=true")
assert [item["id"] for item in standalone_hits] == [alone["id"]], standalone_hits
request("GET", "/assets/search?q=Alpha&ownerConnectionId=" + twin["id"] + "&standalone=true", expected=400)
assert request("GET", "/assets/search?q=Alpha&ownerConnectionId=" + str(uuid.uuid4())) == []
request("GET", "/assets/search?q=Alpha&ownerConnectionId=" + twin["id"], OPERATOR, expected=403)
owned_children = request("GET", "/assets/children?parentAssetId=" + north["id"] + "&ownerConnectionId=" + stand_in["id"])
assert owned_children and all(item["ownerConnectionId"] == stand_in["id"] for item in owned_children), owned_children
assert request("GET", "/assets/children?parentAssetId=" + north["id"] + "&ownerConnectionId=" + twin["id"]) == []
assert request("GET", "/assets/children?parentAssetId=" + north["id"] + "&standalone=true") == []
# A person without asset read access is not told which connections exist.
request("GET", "/assets/owners", OPERATOR, expected=403)
# Where an imported Asset came from: its Connection, kind and the outside system's own id. Hand-made Assets and Groups have none.
alpha = next(item for item in after if item["name"] == "Alpha 1" and item.get("ownerConnectionId") == twin["id"])
assert request("GET", "/assets/search?q=" + alpha["id"] + "&ownerConnectionId=" + stand_in["id"]) == []
assert [item["id"] for item in request("GET", "/assets/search?q=" + alpha["id"] + "&ownerConnectionId=" + twin["id"])] == [alpha["id"]]
source = request("GET", "/assets/" + alpha["id"] + "/source")
assert source["connectionId"] == twin["id"] and source["connectionName"].endswith("foresite twin"), source
assert source["resourceKind"] and source["externalId"] and source["importedAtUtc"], source
assert "snapshot" not in json.dumps(source).lower(), source
request("GET", "/assets/" + alone["id"] + "/source", expected=404)
request("GET", "/assets/" + north["id"] + "/source", expected=404)
request("GET", "/assets/" + alpha["id"] + "/source", OPERATOR, expected=403)
# Views are explicit, connection-owned well selections. Creator identity does not control visibility.
alpha2 = next(item for item in after if item["name"] == "Alpha 2" and item.get("ownerConnectionId") == twin["id"])
selection = [alpha["id"], alpha2["id"]]
view = request("POST", "/asset-views", body={"name": "  ESP Wells  ", "connectionId": twin["id"], "assetIds": selection}, expected=201)
assert view["name"] == "ESP Wells" and view["revision"] == 1 and view["memberCount"] == 2, view
assert view["connectionId"] == twin["id"] and view["canEdit"] and view["canDelete"] and not view["hasUnavailableMembers"], view
assert "visibility" not in view and "definition" not in view, view
request("POST", "/asset-views", body={"name": "esp WELLS", "connectionId": twin["id"], "assetIds": selection}, expected=409)
# Names are unique within a Connection, not across the deployment.
other_alpha = next(item for item in after if item["name"] == "Alpha 1" and item.get("ownerConnectionId") == stand_in["id"])
other_view = request("POST", "/asset-views", body={"name": "ESP Wells", "connectionId": stand_in["id"], "assetIds": [other_alpha["id"]]}, expected=201)
for ids in [[], [alpha["id"], alpha["id"]], [other_alpha["id"]], [alone["id"]], [north["id"]], [str(uuid.uuid4())]]:
    request("POST", "/asset-views", body={"name": "Invalid", "connectionId": twin["id"], "assetIds": ids}, expected=400)
request("POST", "/asset-views", body={"name": "Invalid", "connectionId": str(uuid.uuid4()), "assetIds": selection}, expected=400)
assert request("GET", "/asset-views/" + view["id"] + "/selection") == {"revision": 1, "assetIds": sorted(selection), "unavailableMembers": []}
for offset, name in enumerate(["Alpha 1", "Alpha 2"]):
    page = request("GET", "/asset-views/" + view["id"] + "/members?limit=1&offset=" + str(offset))
    assert [item["name"] for item in page] == [name], page
assert [item["id"] for item in request("GET", "/asset-views/" + view["id"] + "/members?q=Alpha%202")] == [alpha2["id"]]
assert request("GET", "/asset-views/" + view["id"] + "/members?q=%25") == []
# A second user sees the same View automatically with Connection read, but needs explicit mutation permissions.
connection_reader = role("Connection reader", ["connections.read"])
well_reader = role("Well reader", ["assets.read"])
connection_access = grant(other["userId"], connection_reader, "DeploymentWide")
# Asset eligibility requires both Connection metadata access and a paired Asset read grant.
operation_revision = request("GET", "/connections/" + twin["id"])["revision"]
def operation_url(asset, adapter="foresite", revision=operation_revision, connection=twin["id"]):
    return f"/connections/{connection}/assets/{asset}/operations?adapterKey={adapter}&expectedRevision={revision}"
request("GET", operation_url(alpha["id"]), None, expected=401)
request("GET", operation_url(alpha["id"]), OPERATOR, expected=403)
request("GET", operation_url(alpha["id"]), OTHER, expected=404)
well_access = grant(other["userId"], well_reader, "ExactAssets", selection)
eligibility = request("GET", operation_url(alpha["id"]), OTHER)
assert eligibility["assetId"] == alpha["id"] and eligibility["connectionId"] == twin["id"], eligibility
assert eligibility["connectionRevision"] == operation_revision and eligibility["adapterKey"] == "foresite", eligibility
assert eligibility["operations"] and all(item["state"] in ["SourceCheckRequired", "ConnectionTestRequired"] for item in eligibility["operations"]), eligibility
assert all("discovery" not in item["key"].lower() and "command" not in item["key"].lower() for item in eligibility["operations"]), eligibility
assert not {"settings", "externalId", "samples", "value", "values"}.intersection(eligibility), eligibility
request("GET", operation_url(alpha["id"], adapter="cygnet"), OTHER, expected=400)
request("GET", operation_url(alpha["id"], revision=operation_revision + 1), OTHER, expected=409)
request("GET", operation_url(alpha["id"], connection=stand_in["id"]), OTHER, expected=404)
request("GET", operation_url(other_alpha["id"], connection=stand_in["id"]), OTHER, expected=404)
request("GET", f"/connections/{twin['id']}/assets/{alpha['id']}/operations", OTHER, expected=400)

# Live preview binds the saved draft to one authorized imported Asset.
live_author = grant(other["userId"], author_role, "DeploymentWide")
live_draft = request("POST", "/guided-module-drafts", OTHER, dict(guided_content,
    manifestJson=json.dumps(dict(guided_manifest, moduleId="ci.live-" + uuid.uuid4().hex,
        assetRequirements=[dict(guided_manifest["assetRequirements"][0], requiredAssetTypeKey=None)]))))
live_url = "/guided-module-drafts/" + live_draft["id"] + "/rules-live-preview"
live_body = {"expectedRevision": 1, "assetId": alpha["id"]}
request("POST", live_url, ADMIN, live_body, expected=404)
request("POST", live_url, OTHER, dict(live_body, assetId=other_alpha["id"]), expected=404)
request("POST", live_url, OTHER, dict(live_body, expectedRevision=2), expected=409)
live = request("POST", live_url, OTHER, live_body)
assert live["failureCode"] is None and live["result"]["outcomeCode"] == "FILLAGE_NORMAL" and live["revision"] == 1, live
reading, = live["readings"]
assert reading["quantity"] == "PumpFillage" and reading["value"] == 82 and reading["unit"] == "%", live
assert reading["quality"] == "Good" and reading["timestampUtc"], live
assert not {"externalId", "settings", "source"}.intersection(reading), live

compatibility_url = "/guided-module-drafts/" + live_draft["id"] + "/asset-compatibility"
request("POST", compatibility_url, None, live_body, expected=401)
request("POST", compatibility_url, ADMIN, live_body, expected=404)
request("POST", compatibility_url, OTHER, dict(live_body, assetId=other_alpha["id"]), expected=404)
request("POST", compatibility_url, OTHER, dict(live_body, expectedRevision=2), expected=409)
compatible, = request("POST", compatibility_url, OTHER, live_body)["inputs"]
assert compatible["status"] == "Satisfied" and compatible["inputId"] == "fillage", compatible
assert compatible["quantity"] == "PumpFillage" and not compatible.get("reasonCode"), compatible
assert not {"value", "externalId", "settings", "source"}.intersection(compatible), compatible
# ForeSite never reports PumpFillage for an ESP well (alpha2): the asset's well type rules it out before run time,
# surfaced as Unsupported/GUIDED_LIVE_WELL_TYPE_UNSUPPORTED rather than the simulator's generic missing-field failure.
unsupported, = request("POST", compatibility_url, OTHER, dict(live_body, assetId=alpha2["id"]))["inputs"]
assert unsupported["status"] == "Unsupported" and unsupported["reasonCode"] == "GUIDED_LIVE_WELL_TYPE_UNSUPPORTED", unsupported

# A reading that IS valid for the asset's well type but that the provider simply does not report still surfaces as a
# genuine run-time Missing: CurrentSPM is RRL-only (alpha is RRL) and the simulator's well 101 fixture omits it.
spm_manifest = dict(guided_manifest, moduleId="ci.live-spm-" + uuid.uuid4().hex,
    assetRequirements=[dict(guided_manifest["assetRequirements"][0], requiredAssetTypeKey=None)],
    dataRequirements=[number_input("spm", "CurrentSPM", "SPM")])
# A contract with no rules yet: compatibility is checked before any rules are written.
spm_draft = request("POST", "/guided-module-drafts", OTHER, {"manifestJson": json.dumps(spm_manifest)})
spm_compatibility_url = "/guided-module-drafts/" + spm_draft["id"] + "/asset-compatibility"
missing, = request("POST", spm_compatibility_url, OTHER, live_body)["inputs"]
assert missing["status"] == "Missing" and missing["reasonCode"] == "FORESITE_MEASUREMENT_MISSING", missing

history_url = "/guided-module-drafts/" + live_draft["id"] + "/history-preview"
history_body = dict(live_body, inputId="fillage", startUtc="2026-10-31T12:00:00Z",
    endUtc="2026-10-31T13:00:00Z", maximumSamples=2)
request("POST", history_url, ADMIN, history_body, expected=404)
request("POST", history_url, OTHER, dict(history_body, assetId=other_alpha["id"]), expected=404)
request("POST", history_url, OTHER, dict(history_body, expectedRevision=2), expected=409)
request("POST", history_url, OTHER, dict(history_body, inputId="unknown"), expected=400)
request("POST", history_url, OTHER, dict(history_body, maximumSamples=1001), expected=400)
request("POST", history_url, OTHER, dict(history_body, endUtc=history_body["startUtc"]), expected=400)
history = request("POST", history_url, OTHER, history_body)
assert history["quantity"] == "PumpFillage" and not history["truncated"], history
assert [(point["value"], point["unit"], point["quality"]) for point in history["samples"]] == [
    (82, "%", "Unknown"), (79, "%", "Unknown")], history
assert history["samples"][0]["timestampUtc"] < history["samples"][1]["timestampUtc"], history
limited = request("POST", history_url, OTHER, dict(history_body, maximumSamples=1))
assert limited["truncated"] and limited["samples"] == history["samples"][:1], limited
# Site-local anchor resolves on the Server before the existing scoped history read.
site_window = {"endLocal": "2025-11-02T02:00", "timeZoneId": "America/Chicago", "durationMinutes": 240}
site_history = dict(live_body, inputId="fillage", maximumSamples=2, siteWindow=site_window)
request("POST", history_url, ADMIN, site_history, expected=404)
request("POST", history_url, OTHER, dict(site_history, assetId=other_alpha["id"]), expected=404)
request("POST", history_url, OTHER, dict(site_history, expectedRevision=2), expected=409)
site_series = request("POST", history_url, OTHER, site_history)
assert site_series["startUtc"].startswith("2025-11-02T04:00:00"), site_series
assert site_series["endUtc"].startswith("2025-11-02T08:00:00"), site_series
assert [point["value"] for point in site_series["samples"]] == [82, 79], site_series
for local_time in ("2025-11-02T01:30", "2025-03-09T02:30"):
    response = request("POST", history_url, OTHER,
        dict(site_history, siteWindow=dict(site_window, endLocal=local_time)), expected=400)
    assert response["code"] == "GUIDED_HISTORY_SITE_TIME_UNRESOLVED", response
unknown_zone = request("POST", history_url, OTHER,
    dict(site_history, siteWindow=dict(site_window, timeZoneId="Unknown/Site")), expected=400)
assert unknown_zone["code"] == "GUIDED_HISTORY_SITE_ZONE_INVALID", unknown_zone
request("POST", history_url, OTHER, dict(history_body, siteWindow=site_window), expected=400)
request("POST", history_url, OTHER, dict(site_history, siteWindow=dict(site_window, durationMinutes=0)), expected=400)
request("POST", history_url, OTHER, dict(site_history, siteWindow=dict(site_window, endLocal="9999-01-01T00:00")), expected=400)
foresite_scenario("foresite-history-empty")
try:
    empty = request("POST", history_url, OTHER, history_body)
    assert not empty["samples"] and not empty["truncated"], empty
finally:
    foresite_scenario("rod-pump-normal")

# Discovery probes only registered reads for the saved draft's authorized imported well.
quantity_url = "/guided-module-drafts/" + live_draft["id"] + "/quantity-discovery"
trend_body = dict(live_body, capability="WellTrend", startUtc=history_body["startUtc"], endUtc=history_body["endUtc"])
request("POST", quantity_url, None, trend_body, expected=401)
request("POST", quantity_url, ADMIN, trend_body, expected=404)
request("POST", quantity_url, OTHER, dict(trend_body, assetId=other_alpha["id"]), expected=404)
request("POST", quantity_url, OTHER, dict(trend_body, expectedRevision=2), expected=409)
request("POST", quantity_url, OTHER, dict(trend_body, capability="Unknown"), expected=400)
request("POST", quantity_url, OTHER, dict(trend_body, endUtc=trend_body["startUtc"]), expected=400)
trend_quantities = request("POST", quantity_url, OTHER, trend_body)
assert trend_quantities["supported"], trend_quantities
# Every catalogued history field is probed; only the two the simulator trends for the well have values.
assert {(row["quantity"], row["unit"]) for row in trend_quantities["quantities"] if row["status"] == "Observed"} == {
    ("PumpFillage", "%"), ("CurrentSPM", "SPM")}, trend_quantities
assert len(trend_quantities["quantities"]) > 2 and all(row["status"] in ("Observed", "NoSamples", "Unavailable") for row in trend_quantities["quantities"]), trend_quantities
site_trend_body = dict(live_body, capability="WellTrend", siteWindow=site_window)
assert request("POST", quantity_url, OTHER, site_trend_body) == trend_quantities
request("POST", quantity_url, OTHER, dict(trend_body, siteWindow=site_window), expected=400)
request("POST", quantity_url, OTHER, dict(site_trend_body, capability="DailyAverages"), expected=400)
invalid_site_trend = request("POST", quantity_url, OTHER,
    dict(site_trend_body, siteWindow=dict(site_window, endLocal="2025-11-02T01:30")), expected=400)
assert invalid_site_trend["code"] == "GUIDED_HISTORY_SITE_TIME_UNRESOLVED", invalid_site_trend
daily_body = dict(live_body, capability="DailyAverages", startUtc="2026-11-01T00:00:00Z", endUtc="2026-11-03T06:00:00Z")
daily_quantities = request("POST", quantity_url, OTHER, daily_body)
assert daily_quantities == {"supported": True, "quantities": [
    {"quantity": quantity, "unit": "STB/d", "status": "Observed"}
    for quantity in ("TotalFluidRateInferred", "OilRateInferred")]}, daily_quantities
wrong_well = request("POST", quantity_url, OTHER, dict(daily_body, assetId=alpha2["id"]))
assert wrong_well["quantities"][0]["status"] == "Unavailable", wrong_well
foresite_scenario("foresite-history-empty")
try:
    for body in (trend_body, daily_body):
        empty_catalog = request("POST", quantity_url, OTHER, body)
        assert empty_catalog["supported"] and empty_catalog["quantities"], empty_catalog
        assert all(row["status"] in ("NoSamples", "Unavailable") for row in empty_catalog["quantities"]), empty_catalog
finally:
    foresite_scenario("rod-pump-normal")

well_test_body = dict(live_body, capability="WellTest")
request("POST", quantity_url, OTHER, dict(well_test_body, startUtc=trend_body["startUtc"]), expected=400)
rrl_discovery = request("POST", quantity_url, OTHER, well_test_body)
assert rrl_discovery["wellTest"]["status"] is None, rrl_discovery
assert rrl_discovery["quantities"] == [{"quantity": "Oil", "unit": None, "status": "Reported"}], rrl_discovery
test_discovery = request("POST", quantity_url, OTHER, dict(well_test_body, assetId=alpha2["id"]))
assert test_discovery["wellTest"]["sampleDate"].endswith("-06:00"), test_discovery
assert test_discovery["wellTest"]["status"] == "Review", test_discovery
assert test_discovery["wellTest"]["classification"] == "RejectedTest", test_discovery
assert test_discovery["wellTest"]["validation"] == "Oil rate above acceptance limit", test_discovery
assert test_discovery["quantities"] == [
    {"quantity": quantity, "unit": None, "status": "Reported"} for quantity in ("Oil", "Water")], test_discovery
bravo = next(item for item in after if item["name"] == "Bravo 1" and item.get("ownerConnectionId") == twin["id"])
bravo_body = dict(well_test_body, assetId=bravo["id"])
request("POST", quantity_url, OTHER, bravo_body, expected=404)
bravo_reader = role("Well test empty fixture reader", ["assets.read"])
bravo_access = grant(other["userId"], bravo_reader, "ExactAssets", [bravo["id"]])
try:
    no_test = request("POST", quantity_url, OTHER, bravo_body)
    assert no_test == {"supported": True, "quantities": [], "evidenceStatus": "NoTest"}, no_test
finally:
    retire(other["userId"], bravo_access)
foresite_scenario("foresite-well-test-wrong-well")
try:
    request("POST", quantity_url, OTHER, well_test_body, expected=503)
finally:
    foresite_scenario("rod-pump-normal")
surveillance_body = dict(live_body, capability="CurrentValues")
for asset, fillage_status in ((alpha, "CurrentObserved"), (alpha2, "NoReading")):
    surveillance = request("POST", quantity_url, OTHER, dict(surveillance_body, assetId=asset["id"]))
    assert surveillance["supported"] and surveillance["evidenceStatus"] == "ApplicabilityUnverified", surveillance
    fillage = next(row for row in surveillance["quantities"] if row["quantity"] == "PumpFillage")
    assert fillage["status"] == fillage_status, surveillance

# Production days preserve aggregate period offsets and distinguish zero from a missing value.
production_url = "/guided-module-drafts/" + live_draft["id"] + "/production-days-preview"
production_body = dict(live_body, startUtc="2026-11-01T00:00:00Z", endUtc="2026-11-03T06:00:00Z")
request("POST", production_url, None, production_body, expected=401)
request("POST", production_url, ADMIN, production_body, expected=404)
request("POST", production_url, OTHER, dict(production_body, assetId=other_alpha["id"]), expected=404)
request("POST", production_url, OTHER, dict(production_body, expectedRevision=2), expected=409)
request("POST", production_url, OTHER, dict(production_body, endUtc=production_body["startUtc"]), expected=400)
production = request("POST", production_url, OTHER, production_body)
assert production["unit"] == "STB/d" and production["retrievedAtUtc"], production
assert [day["value"] for day in production["days"]] == [0, None], production
assert production["days"][1]["start"].endswith("-06:00") and production["days"][1]["end"].endswith("-06:00"), production
assert set(production) == {"unit", "retrievedAtUtc", "days"}, production
assert all(set(day) == {"start", "end", "value"} for day in production["days"]), production
request("POST", production_url, OTHER, dict(production_body, assetId=alpha2["id"]), expected=503)
foresite_scenario("foresite-history-empty")
try:
    empty_production = request("POST", production_url, OTHER, production_body)
    assert not empty_production["days"], empty_production
finally:
    foresite_scenario("rod-pump-normal")


# Stored cards retain the paired arrays, source capture times and Unknown quality.
cards_url = "/guided-module-drafts/" + live_draft["id"] + "/surface-cards-preview"
request("POST", cards_url, None, live_body, expected=401)
request("POST", cards_url, ADMIN, live_body, expected=404)
request("POST", cards_url, OTHER, dict(live_body, assetId=other_alpha["id"]), expected=404)
request("POST", cards_url, OTHER, dict(live_body, expectedRevision=2), expected=409)
card_preview = request("POST", cards_url, OTHER, live_body)
assert card_preview["quality"] == "Uncertain" and card_preview["retrievedAtUtc"], card_preview
assert [card["kind"] for card in card_preview["cards"]] == ["CURRENT", "FULL"], card_preview
for card in card_preview["cards"]:
    assert card["position"] == [0, 5, 12, 10, 2, 0] and len(card["load"]) == 6, card
    assert card["positionUnit"] == "in" and card["loadUnit"] == "lb" and card["capturedAtUtc"], card
    assert not {"source", "externalId", "settings"}.intersection(card), card
empty_cards = request("POST", cards_url, OTHER, dict(live_body, assetId=alpha2["id"]))
assert empty_cards == {"quality": None, "retrievedAtUtc": None, "cards": []}, empty_cards

visible_view = request("GET", "/asset-views/" + view["id"], OTHER)
assert visible_view["memberCount"] == 2 and not visible_view["canEdit"] and not visible_view["canDelete"], visible_view
assert view["id"] in {item["id"] for item in request("GET", "/asset-views", OTHER)}
request("POST", "/asset-views", OTHER, {"name": "Denied", "connectionId": twin["id"], "assetIds": selection}, expected=403)
request("PUT", "/asset-views/" + view["id"], OTHER, {"expectedRevision": 1, "name": "Denied", "assetIds": selection}, expected=403)
request("DELETE", "/asset-views/" + view["id"] + "?expectedRevision=1", OTHER, expected=403)
editor_role = role("View editor", ["asset-views.edit"])
editor_access = grant(other["userId"], editor_role, "DeploymentWide")
updated = request("PUT", "/asset-views/" + view["id"], OTHER, {"expectedRevision": 1, "name": "ESP subset", "assetIds": [alpha["id"]]})
assert updated["revision"] == 2 and updated["memberCount"] == 1, updated
request("PUT", "/asset-views/" + view["id"], body={"expectedRevision": 1, "name": "Stale", "assetIds": selection}, expected=409)
assert request("GET", "/asset-views/" + view["id"] + "/selection")["assetIds"] == [alpha["id"]]
# A restricted reader cannot obtain hidden IDs or erase the hidden portion through a replacement update.
updated = request("PUT", "/asset-views/" + view["id"], body={"expectedRevision": 2, "name": "ESP subset", "assetIds": selection})
retire(other["userId"], well_access)
request("POST", quantity_url, OTHER, well_test_body, expected=404)
request("POST", quantity_url, OTHER, trend_body, expected=404)

request("POST", live_url, OTHER, live_body, expected=404)
request("POST", compatibility_url, OTHER, live_body, expected=404)
request("POST", history_url, OTHER, history_body, expected=404)
request("POST", production_url, OTHER, production_body, expected=404)
request("POST", cards_url, OTHER, live_body, expected=404)
request("GET", operation_url(alpha["id"]), OTHER, expected=404)
partial_access = grant(other["userId"], well_reader, "ExactAssets", [alpha["id"]])
request("GET", operation_url(alpha2["id"]), OTHER, expected=404)
assert request("GET", operation_url(alpha["id"]), OTHER)["assetId"] == alpha["id"]
partial = request("GET", "/asset-views/" + view["id"], OTHER)
assert partial["memberCount"] == 1 and partial["hasUnavailableMembers"] and not partial["canEdit"], partial
request("GET", "/asset-views/" + view["id"] + "/selection", OTHER, expected=400)
request("PUT", "/asset-views/" + view["id"], OTHER, {"expectedRevision": 3, "name": "Partial", "assetIds": [alpha["id"]]}, expected=400)
# Losing Connection access removes all View routes, including mutations when edit is still granted.
retire(other["userId"], connection_access)
request("POST", quantity_url, OTHER, well_test_body, expected=403)
request("POST", live_url, OTHER, live_body, expected=403)
request("POST", compatibility_url, OTHER, live_body, expected=403)
request("POST", history_url, OTHER, history_body, expected=403)
request("POST", production_url, OTHER, production_body, expected=403)
request("POST", cards_url, OTHER, live_body, expected=403)
retire(other["userId"], live_author)
request("GET", operation_url(alpha["id"]), OTHER, expected=403)
for suffix in ["", "/members", "/selection"]:
    request("GET", "/asset-views/" + view["id"] + suffix, OTHER, expected=403)
request("PUT", "/asset-views/" + view["id"], OTHER, {"expectedRevision": 3, "name": "Denied", "assetIds": selection}, expected=403)
request("GET", "/asset-views", OPERATOR, expected=403)
retire(other["userId"], partial_access)
retire(other["userId"], editor_access)
request("DELETE", "/asset-views/" + view["id"] + "?expectedRevision=1", expected=409)
request("DELETE", "/asset-views/" + view["id"] + "?expectedRevision=3", expected=204)
request("DELETE", "/asset-views/" + other_view["id"] + "?expectedRevision=1", expected=204)
request("GET", "/asset-views/" + view["id"], expected=404)
view_audit = request("GET", "/security/audit-events?limit=100&actionPrefix=asset-view.")["items"]
assert {"asset-view.created", "asset-view.updated", "asset-view.deleted"} <= {item["action"] for item in view_audit}
request("DELETE", "/connections/" + stand_in["id"], expected=409)
request("DELETE", "/connections/" + not_foresite["id"], expected=204)
request("DELETE", "/connections/" + down["id"], expected=204)
assert {item["id"] for item in request("GET", "/connections")} >= {created["id"], broken["id"]}
request("DELETE", "/connections/" + broken["id"], expected=204)
request("DELETE", "/connections/" + created["id"], expected=204)
request("GET", "/connections/" + created["id"], expected=404)
audit = request("GET", "/security/audit-events?limit=100&actionPrefix=connection.")["items"]
actions = {item["action"] for item in audit}
assert {"connection.created", "connection.updated", "connection.tested", "connection.discovered", "connection.imported", "connection.deleted"} <= actions, actions
assert not any("127.0.0.1:5091" in json.dumps(item) for item in audit if item["action"].startswith("connection.")), "settings values must not be audited"
print("Live grant HTTP matrix passed: paired scopes, no descendant inheritance, global/resource separation, protected administration, untrusted-group denial and fresh revocation.")
