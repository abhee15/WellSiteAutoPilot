# Native Windows browser diagnostic

This diagnostic answers the real Windows browser release gate: does Windows Integrated
Authentication work from a real browser against the WellSite AutoPilot server?

The Windows fixture (`tools/ci/windows-browser/Invoke-WindowsFixture.ps1`) runs on a
disposable Windows machine. It builds the SPA and native server, provisions a disposable
PostgreSQL database and native Windows user/group, and runs the browser probe.
It has not yet established Windows browser coverage. No authentication
architecture change or request-serialization workaround is selected.

The probe uses the installed Microsoft Edge WebDriver and its real browser,
under the invoking Windows process identity. It supplies no browser HTTP
credentials, synthetic identity headers, saved authentication state or forms.
The authenticated browser identity must match the native Windows process user.
A final 401, generic browser credentials or a rendered login prompt is not proof
of Windows Integrated Authentication.

Each scenario starts a new browser profile. Equivalent origin policy is tested
in separate invocations so a successful warm session cannot mask a cold failure.

| Scenario | Start | Required evidence |
| --- | --- | --- |
| Identity navigation | Fresh browser directly opens `/api/v1/security/me` | Native Windows identity matches the returned identity |
| Sequential | Anonymous health page, then one API fetch at a time | Identity match and final statuses for all configured routes |
| Cold concurrent | Anonymous health page, then parallel identity and resource calls | Per-call final status and opaque correlation ID |
| Warm concurrent | Successful native identity navigation, then parallel calls | Compare additional connections with the cold case |
| SPA | Fresh browser loads the Kestrel-hosted built application | Authorized navigation loads, identity matches, resource calls finish |

The caller must use a disposable bootstrap administrator for the full resource
matrix. A 403 from an authenticated user without grants is an authorization
result, not evidence that the browser handshake failed. Separate denied-access
and group-mapping cases belong to the following coverage expansion.

## Local probe use

Run the existing native baseline first, under the same Windows logon:

```powershell
./tools/ci/verify-windows-negotiate.ps1 -BaseUrl http://localhost:5080
./tools/ci/windows-browser/Invoke-BrowserProbe.ps1 -BaseUrl http://localhost:5080 -Policy Default -OutputPath ./diagnostics/default.json
./tools/ci/windows-browser/Invoke-BrowserProbe.ps1 -BaseUrl http://localhost:5080 -Policy OriginAllowlist -OutputPath ./diagnostics/allowlisted.json
```

Record default-policy failures; do not silently replace them with the allowlist
result. Edge normally detects intranet servers when AuthServerAllowlist is not
configured, and policy changes require browser restart. The explicit probe uses
an origin-specific browser launch argument; its observed behavior must be
reported rather than assuming that it overrides managed policy.

The report deliberately marks topology as caller-unverified and connection
evidence as missing. Browser scenario success alone does not close the release gate.
Domain coverage remains NOT EXECUTED in the local fixture.

## Fixture and evidence limits

The fixture is run on request only; the regular automated tests do not execute it.
No native result is claimed from portable parsing or from the regular automated tests.

The fixture requires a disposable Windows 2025 machine with PostgreSQL 17 installed.
It creates a uniquely named database, starts checksum-pinned NATS, and serves the
built application directly from a known Kestrel process in Negotiate mode. Windows
authentication diagnostic logging (`Diagnostics:WindowsAuthentication`) is opt-in;
the server refuses it outside the automated-test hosting environment or with another
authentication mode.

The generated Windows password exists only in memory and a credential object
used to create the fresh native process; it is never passed in arguments,
environment variables or files. The child verifies its expected native user SID
and enabled local group SID before any authentication probe. These checks prove
the local token fixture, not WSA group-grant authorization or AD membership.

`fixture.json` records native baseline results, policy outcomes, opaque server
correlation/connection observations, cleanup status and a distinct domain
NOT EXECUTED result. The standalone browser reports retain their explicit
caller-unverified topology/connection labels; use the fixture report for the
combined evidence. A successful native run requires both policies and all
scenarios, a 401 Negotiate challenge, an authenticated 200, a matching final
server observation for every reported browser fetch, and successful cleanup.
A failed default policy remains a failed result even when an explicit allowlist
works. Inspect per-call correlation IDs alongside server observations to compare
challenge progression and connection reuse; the presence of observations alone
does not diagnose the cause.

After every run a summary (`Write-DiagnosticSummary.ps1`) gives the sanitized
outcome: fixture failure stage and type, native-session result, per-scenario
status and HTTP status counts. It reads only the three sanitized reports, reduces
every value to a safe token, and never fails the run, so the failing stage is
readable without opening the reports.

Only three named JSON reports are kept. Raw process logs, profiles, usernames,
SID values, claims, headers, tokens, bodies, screenshots, HAR and database
contents are never kept. Process trees, the database, local
account/group, profile and temporary files are removed in `finally`. Unexpected
failures record a fixed failure stage without exporting exception messages.

Before selecting an authentication fix, run this diagnostic and inspect actual challenge/connection progression. Group-grant
mapping, multiple memberships, revocation followed by a fresh logon, and the
separate domain AD/SPN/Kerberos matrix remain follow-up coverage. Local VM success
cannot close the domain gate.

## Unprovisioned Windows user

The fixture also logs on a second fresh local user who is not the bootstrap administrator and belongs to no fixture group. It must authenticate through Negotiate (not 401) and receive 200 with no effective permissions, because identity provisioning never grants authority. The result is reported as `UnprovisionedUser` in `fixture.json` and the summary, and as `unprovisioned-session.json`. It is advisory in this first increment: it does not change `LocalCoverage`, so the browser-policy evidence stays unambiguous. Group-scoped positive cases and nested groups follow.

## Primary references

- [Edge AuthServerAllowlist policy](https://learn.microsoft.com/en-us/deployedge/microsoft-edge-policies/AuthServerAllowlist)
- [Use WebDriver with Microsoft Edge](https://learn.microsoft.com/en-us/microsoft-edge/webdriver-chromium/)
