#!/usr/bin/env python3
"""Verify the built-in Operator, Engineer and Admin roles against every API route on a live Server.

The paired-grant journey (verify_grant_administration.py) proves the grant model with roles it builds itself. This
check proves the roles a deployment actually starts with: a user given a built-in role receives exactly that role's
permissions, and every reviewed route answers 403 for that user exactly when the route's policy needs a permission
the role does not hold. Without an identity, every route answers 401.

Nothing here is a second copy to keep in step. The routes and their policies come from the reviewed inventory in
check_api_authorization.py, the permission strings from WellSitePermissions.cs, the policies from WellSitePolicies.cs
and the built-in role contents from RolePermissionMap.cs (which SecurityPersistenceTests keeps equal to the database
seed). A route, policy or role change is therefore exercised here the moment it lands.

Probes never change data: path identifiers are fresh random GUIDs, and write bodies are a JSON array, which no request
contract binds, so a permitted caller gets a 4xx before any handler runs and a refused caller gets 403 first.
"""
from __future__ import annotations

import importlib.util
import json
import os
from pathlib import Path
import re
import sys
import urllib.error
import urllib.request
import uuid

ROOT = Path(__file__).resolve().parents[2]
SECURITY = ROOT / "src/server/WellSiteAutoPilot.Application/Security"
POLICIES = ROOT / "src/server/WellSiteAutoPilot.Server/Security/WellSitePolicies.cs"
BUILT_IN_ROLES = ("Admin", "Engineer", "Operator")
_CONSTANT = re.compile(r'public const string (\w+) = "([^"]+)";')


def permission_catalog(root: Path = ROOT) -> dict[str, str]:
    """WellSitePermissions constant name -> permission string."""
    text = (root / SECURITY.relative_to(ROOT) / "WellSitePermissions.cs").read_text(encoding="utf-8")
    return dict(_CONSTANT.findall(text))


def built_in_role_permissions(root: Path = ROOT) -> dict[str, frozenset[str]]:
    """Each built-in role's permissions as RolePermissionMap.cs defines them."""
    catalog = permission_catalog(root)
    text = (root / SECURITY.relative_to(ROOT) / "RolePermissionMap.cs").read_text(encoding="utf-8")
    roles: dict[str, frozenset[str]] = {}
    for role in BUILT_IN_ROLES:
        start = text.find(f"[ApplicationRole.{role}]")
        if start < 0:
            raise ValueError(f"RolePermissionMap.cs no longer defines {role}")
        block = text[start:text.find("StringComparer.Ordinal", start)]
        if "WellSitePermissions.All" in block:
            roles[role] = frozenset(catalog.values())
            continue
        names = re.findall(r"WellSitePermissions\.(\w+)", block)
        unknown = [name for name in names if name not in catalog]
        if unknown or not names:
            raise ValueError(f"{role} names permissions that WellSitePermissions.cs does not define: {unknown}")
        roles[role] = frozenset(catalog[name] for name in names)
    return roles


def policy_permissions(root: Path = ROOT) -> dict[str, tuple[str, ...]]:
    """Policy name -> the permissions of which a caller needs at least one.

    A policy that aliases one permission needs that permission. A policy with its own string must be registered with
    GrantAnyPermissionRequirement; any other shape is refused, so a new kind of policy is reviewed here, not guessed.
    """
    catalog = permission_catalog(root)
    text = (root / POLICIES.relative_to(ROOT)).read_text(encoding="utf-8")
    policies = {name: (catalog[target],) for name, target in
                re.findall(r"public const string (\w+) = WellSitePermissions\.(\w+);", text)}
    for name, _ in _CONSTANT.findall(text):
        registered = re.search(
            rf"AddPolicy\(\s*{name}\b.*?GrantAnyPermissionRequirement\(\s*\[([^\]]+)\]", text, re.DOTALL)
        if registered is None:
            raise ValueError(f"policy {name} is not an any-of permission policy this check understands")
        policies[name] = tuple(catalog[item] for item in re.findall(r"WellSitePermissions\.(\w+)", registered.group(1)))
    return policies


def reviewed_routes(root: Path = ROOT) -> list[tuple[str, str, str, tuple[str, ...]]]:
    """(method, route, endpoint name, permissions of which one is needed; empty when any signed-in user may call)."""
    spec = importlib.util.spec_from_file_location("check_api_authorization", root / "tools/ci/check_api_authorization.py")
    inventory = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(inventory)
    policies = policy_permissions(root)
    return [(method, route, name, policies[policy] if policy else ())
            for (method, route), (name, policy) in inventory.EXPECTED_ENDPOINTS.items()]


def probe_path(route: str) -> str:
    """The route with every parameter replaced by a value that names nothing that exists."""
    route = re.sub(r"\{[^}:]+:guid\}", lambda _: str(uuid.uuid4()), route)
    route = re.sub(r"\{[^}:]+:int\}", "1", route)
    return re.sub(r"\{[^}]+\}", lambda _: "wsa-probe-" + uuid.uuid4().hex[:8], route)


def is_refused(required: tuple[str, ...], granted: frozenset[str]) -> bool:
    return bool(required) and not any(permission in granted for permission in required)


def check_route_answer(identity: str, method: str, route: str, required: tuple[str, ...],
                       granted: frozenset[str], status: int) -> str | None:
    """The problem with one answer, or None when it is what the role's permissions call for."""
    if 200 <= status < 300 and method != "GET":
        return f"{identity}: {method} {route} changed data ({status}); the probe must never succeed on a write"
    if status >= 500:
        return f"{identity}: {method} {route} failed with {status}"
    refused = is_refused(required, granted)
    if refused and status != 403:
        return f"{identity}: {method} {route} answered {status}, but the role lacks {' or '.join(required)}"
    if not refused and status in (401, 403):
        return f"{identity}: {method} {route} answered {status}, but the role holds what the route needs"
    return None


class Client:
    def __init__(self, base_url: str):
        self.base_url = base_url.rstrip("/") + "/api/v1"

    def send(self, method: str, path: str, identity: str | None, body: bytes | None = None,
             content_type: str = "application/json") -> tuple[int, object]:
        headers = {"X-Correlation-ID": "ci-built-in-roles"}
        if identity is not None:
            headers["X-WSA-Test-Identity"] = identity
        if body is not None:
            headers["Content-Type"] = content_type
        request = urllib.request.Request(self.base_url + path, data=body, headers=headers, method=method)
        try:
            response = urllib.request.urlopen(request, timeout=30)
        except urllib.error.HTTPError as error:
            response = error
        with response:
            payload = response.read().decode()
        try:
            return response.code, json.loads(payload) if payload else None
        except json.JSONDecodeError:
            return response.code, payload

    def json(self, method: str, path: str, identity: str, body: object = None, expected: int = 200) -> object:
        status, payload = self.send(method, path, identity, None if body is None else json.dumps(body).encode())
        if status != expected:
            raise AssertionError(f"{method} {path}: expected {expected}, got {status}: {payload}")
        return payload

    def probe(self, method: str, route: str, identity: str | None) -> int:
        path = probe_path(route)
        if method in ("POST", "PUT"):
            status, _ = self.send(method, path, identity, b"[]")
            if status == 415:
                # Package and project uploads take raw bytes; an empty body is just as unbindable.
                status, _ = self.send(method, path, identity, b"", "application/octet-stream")
            return status
        return self.send(method, path, identity)[0]


def grant_built_in_role(client: Client, administrator: str, identity: str, role: dict) -> frozenset[str]:
    """Give a new user the built-in role with both scopes it is meant for, and return what the server reports."""
    user = client.json("GET", "/security/me", identity)
    if user["permissions"]:
        raise AssertionError(f"{identity} had permissions before any grant: {user['permissions']}")
    # Deployment-wide permissions (connections, the logic catalog) and Asset permissions are granted separately by
    # design (ADR-006): an Asset scope never confers a deployment-wide permission, and the reverse.
    for scope in ("DeploymentWide", "AllAssets"):
        client.json("POST", f"/security/users/{user['userId']}/grants", administrator, {
            "roleId": role["roleId"], "expectedRoleRevision": role["revision"], "scopeKind": scope, "assetIds": []},
            expected=201)
    return frozenset(client.json("GET", "/security/me", identity)["permissions"])


def main(base_url: str) -> int:
    client = Client(base_url)
    administrator = os.environ.get("WSA_CI_ADMINISTRATOR", r"CI\wsa-admin")
    expected = built_in_role_permissions()
    routes = reviewed_routes()
    problems: list[str] = []

    roles = {item["name"]: item for item in client.json("GET", "/security/roles", administrator)
             if item.get("isSystem")}
    if set(roles) != set(BUILT_IN_ROLES):
        raise AssertionError(f"built-in roles on the server are {sorted(roles)}")

    suffix = uuid.uuid4().hex[:8]
    people: dict[str, tuple[str, frozenset[str]]] = {
        "Admin": (administrator, frozenset(client.json("GET", "/security/me", administrator)["permissions"]))}
    for role in ("Engineer", "Operator"):
        identity = rf"CI\built-in-{role.lower()}-{suffix}"
        people[role] = (identity, grant_built_in_role(client, administrator, identity, roles[role]))

    for role, (_identity, granted) in people.items():
        if granted != expected[role]:
            problems.append(f"{role}: the server's permissions differ from RolePermissionMap.cs by "
                            f"{sorted(granted ^ expected[role])}")

    counts = {role: 0 for role in people}
    for method, route, _name, required in routes:
        status = client.probe(method, route, None)
        if status != 401:
            problems.append(f"anonymous: {method} {route} answered {status}, expected 401")
        for role, (identity, granted) in people.items():
            status = client.probe(method, route, identity)
            problem = check_route_answer(identity, method, route, required, granted, status)
            if problem:
                problems.append(problem)
            elif status != 403:
                counts[role] += 1

    if problems:
        print("\n".join(problems), file=sys.stderr)
        return 1
    summary = ", ".join(f"{role} reaches {count}" for role, count in counts.items())
    print(f"Built-in roles verified on {len(routes)} routes: {summary}; every other route answered 403, "
          "and every route answered 401 without an identity.")
    return 0


if __name__ == "__main__":
    sys.exit(main(sys.argv[1] if len(sys.argv) > 1 else "http://127.0.0.1:5080"))
