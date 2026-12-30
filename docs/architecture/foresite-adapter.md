# ForeSite adapter

The `foresite` adapter lets an engineer create a connection to a ForeSite installation. The adapter tests the connection and discovers wells with source-scoped queries.
See `foresite-discovery-contracts.md` for the POC evidence and
`../design/foresite-discovery-import-refresh-plan.md` for import and refresh planning.

## Setting
| Setting | Meaning |
|---|---|
| ForeSite address (`baseUrl`) | Where ForeSite's web services answer, for example `http://foresite-server`. Required. |

## Identity
ForeSite uses Windows authentication. The Integration Gateway calls it as **its own Windows account**, so that
account needs a ForeSite login and the assets it should see (ForeSite scopes reads by the caller's assigned
assets). Choose the account at install time (`installer/README.md`, "The Integration Gateway's account"); a
group-managed service account is recommended. Connection settings never select the account, and the test result
states which account was used.

## What "Test" does
An authenticated token handshake followed by `SurfaceNetworkService/Asset/All`. ForeSite has no health endpoint and `Administration/ServiceStatus`
takes about 16 seconds and reports on services AutoPilot does not need, so the cheap read that needs the same
permission discovery will is used instead.

| Answer | Outcome | Message says |
|---|---|---|
| 200 | Healthy | ForeSite answered and allowed this account |
| 401 / 403 | Needs attention | Reachable but did not accept the account; give it a ForeSite login |
| 404 | Needs attention | Not ForeSite's web services; check the address |
| other status | Needs attention | ForeSite answered with an error; wait if it has just started |
| refused / no route / 10 s timeout | Unreachable | Could not be reached (ForeSite can take about 90 seconds to be ready after it starts) |

A successful test must return a JSON array. ForeSite `FullErrorMessage` is shown when present, bounded to
1,024 characters by the adapter; raw response bodies and transport exception text are not displayed.

## Support position
ForeSite exposes no version endpoint, so compatibility is never claimed from the connection alone. The profile
the discovery slice was exercised against is ForeSite 5.7.1 (WellService). The live check is opt-in:
`FORESITE_BASE_URL=http://server dotnet run --project tests/WellSiteAutoPilot.ForeSiteAdapterTests` as a Windows
identity ForeSite knows. The recorded checks always run with the automated tests.

## Discovery

After the token handshake, read `Wells/UserAssets`, then post the returned asset IDs plus `0` to
`Wells/Well/Filter`. Post the identical scope to `WellConfig/GetWellAutonomousControlGroupData` and join
its device types by WellId. Never call `Wells/All` or submit an empty asset filter. ForeSite enforces
source access for the Gateway account, including whether it may read unmapped wells.

The same session cookie and Windows credentials cover every request. A 401 refreshes the token once and
replays the exact POST body; other failures are not retried. Required invalid inventories are incomplete;
optional device failures retain wells and emit a warning. Blank device types stay unknown. Existing
`PrincipalDeviceType` is used only as a fallback. An empty well list avoids a device lookup.

Discovery/import do not yet reconcile already-imported wells. The refresh plan separates new wells,
changed source facts/paths and inconclusive absence, with explicit review before changes to Assets.

## Current controller reads

The saved-connection Shadow path reads the catalogued surveillance quantities
(`ForeSiteSurveillanceCatalogue`: the numeric fields of the well-status document,
for example CurrentPumpFillage, RunTimeYesterday and TubingPressure) through
Surveillance. Values are read in ForeSite's default (imperial) unit system; the
document's own unit for each field must match the catalogue or the read fails with
`FORESITE_UNIT_MISMATCH`, and a value is never converted. The Integration Gateway's
Windows account must have that unit system configured. It uses LastGoodScanTime for successful datagroup acquisition,
with module freshness checked independently. ForeSite owns site-specific CygNet
UDC mapping; AutoPilot addresses ForeSite field names. See
[controller acquisition semantics](../implementation/foresite-controller-acquisition.md)
for the quality definition, exclusions and tests. Trends remain a historical-data
capability, not a replacement current-read path.

## Well test and setpoint reads

Well test and setpoint quantities (`well-test.*`, `well-test-valid.*`, `setpoint.*` operations) are read with the
same session and the same Integration Gateway Windows account as everything else on the connection (see
Identity, above) -- there is no separate account or unit configuration for these reads. ForeSite itself resolves
the unit for every field of a well test from the *calling account's* unit-system preference (it has no
per-well or per-quantity fixed unit of its own), so because that account's unit system is the same required,
install-time-configured imperial/US setting the current-controller-read path depends on, a well test's reported
unit is expected to be stable for a given connection in practice, not arbitrary.

For well test inputs (`well-test.*`, `well-test-valid.*`), the authoring UI does not ask for a unit and does not
pin a `canonicalUnit` on the input: the author is trusted to assume the Gateway account's configured unit system
applies, matching the current-controller-read path, and whatever unit ForeSite reports for a field is accepted
as-is with no `EXECUTION_INPUT_UNIT_MISMATCH` check at execution (that check only runs when `canonicalUnit` is
non-null). This was a deliberate simplification: unlike Surveillance quantities, well test quantities have no
adapter-owned fixed-unit catalogue (ForeSite's full well test record spans around 100 numeric fields, most
without an authoritative imperial unit string available to hardcode without live verification per field), so
building and maintaining one, or requiring the author to type and have one strictly validated, was judged not
worth the added complexity for now. Setpoint inputs (`setpoint.*`) are unchanged: the author still enters a unit
and it is still checked at execution, since a setpoint is written back to the controller rather than only read.
If the Gateway account's unit-system preference is ever changed in ForeSite, well test values would silently
start arriving in a different unit with no error raised; there is no proactive detection of that change today,
and no validation safety net for well test units specifically (tracked separately, see
`gap-foresite-unit-metadata` / `gap-foresite-unit-system-churn`).

## Asset attributes

The well's controller device type (`DeviceType`) and its well type (`WellType`) are declared as asset attributes
(`attribute.device-type`, `attribute.well-type`; capability `asset.attribute`, description version 4), so a module can
branch on the controller, for example WellPilot against other controllers, without the operator keeping a setting in step.
Both read the well's own record (`Wells/Well/{id}`) through the same session and Gateway account as every other read.

- `DeviceType` is resolved exactly as discovery records the `deviceType` attribute: the row for the well in
  `WellConfig/GetWellAutonomousControlGroupData`, posted with the well's own asset (`AssetId`, or `0` for an unmapped
  well), else the well's `PrincipalDeviceType`. A blank value is not known. A failed or unreadable device-type call
  fails the read (`FORESITE_DEVICE_TYPE_READ_FAILED`, `FORESITE_DEVICE_TYPE_INVALID`); it never falls back silently.
- `WellType` is the abbreviation the well's classification uses (`RRL`, `ESP` and so on, `ForeSiteWellTypes`).
- A value ForeSite does not know fails with `FORESITE_ATTRIBUTE_MISSING`, which the descriptor declares as no value, so an
  optional attribute input is left out of the run.
- The value is text with no unit, quality Uncertain, stamped at the read (`RetrievalTime`); the record's change date is not
  an observation time.

The device type examples the descriptor offers to authors are the device types seen on the test server in
[foresite-discovery-contracts.md](foresite-discovery-contracts.md); they are suggestions, never a limit. Not yet verified
live: the cost of the device-type call on a server with many wells per asset (the call answers for the whole asset), and
whether `PrincipalDeviceType` is filled by the single-well read on a real server. The UNICO originals also need the Gibbs
analysis method, which no ForeSite read here serves yet, so it stays a module setting.
