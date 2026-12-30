# CygNet connection adapter

Adapter key `cygnet` (the CygNet adapter): capabilities `AssetDiscovery` and `CurrentData`. Facilities become assets, grouped by CygNet
category and facility type. Reads use the standard authorized read plan via Gateway `POST /adapters/cygnet/current`.

## Connection settings

| Key | Meaning |
|---|---|
| `domain` | CygNet domain id (e.g. `27212`). The connection form offers the domains this server's CygNet client already knows (ADR-012); any other id can still be typed |
| `siteService` | Optional. A UIS `site.service` (e.g. `CYG_DEMO.UIS`) limits the connection to that service; blank covers every facility service the domain lists. The FAC service is resolved from each one's association |
| `facilityFilter` | optional wildcard on facility id (e.g. `RPOC_00*`) |
| `pointMap` | optional per-connection override: `Quantity=UDC\|unit;...` |

## Backend

CygNet connections work like ForeSite connections: each one names its own domain and site.service, and the Gateway connects
to that real CygNet system. There is no simulated CygNet and no backend setting. The Gateway uses the CygNet client components already installed on its server (CygConn, CExplorer or a CygNet server install);
WSA never installs, registers or ships CygNet, and no special build is needed. It finds the CygNet API folder, in order, from:
the Gateway setting `CygNet:LibraryPath` (appsettings or `CygNet__LibraryPath`), the `CYGNET_LIBRARY_PATH` environment variable,
the folder of the registered CygNet COM server (`CxCvsLib.CvsClient`), then `C:\CygNet\Support64` and `C:\CygNet\Support`. A folder
counts only if it holds `CygNet.API.Facilities.dll`. A laptop without CygNet can still add a connection: the test runs on the
Gateway server, and a server without CygNet reports that CygNet is not installed there. If the CygNet server cannot be reached
the connection reports `Connection error: a connection to CygNet domain N cannot be established`. The only simulator is
the Provider Simulator; the CygNet offline tests use a test double that lives in the test project.

Default quantity to UDC map: PumpFillage `RRLPFILAVG` %, CasingPressure `PRCASXIN` psi, TubingPressure `PRTUBXIN` psi,
RodLoad `RRLMXLDDLY` lb. MotorAmps is unmapped by default (`CYGNET_QUANTITY_UNSUPPORTED`) and needs a `pointMap` entry.
A connection's `pointMap` replaces or adds to the defaults; there is no Gateway-wide override.

Units come from the source. Each current or history read also reads the point's PNT record and maps its `PrimaryUnits` through
`CygNetUnits`, which knows CygNet's spellings of each unit (`sec` and `s` are `second`, `percent` is `%`, `MCFD` is `Mscf/d`, and
so on) and converts within a kind (`min` to `second`, `kPa` to `psi`, `F` to `C`). A point with no unit takes the unit configured
for it. A unit the table does not know, on either side, fails with `CYGNET_UNIT_UNMAPPED` unless the two read the same; units of
different kinds fail with `CYGNET_UNIT_MISMATCH`; `lb` and `lbf` stay distinct.

When a module asks for a unit (an input's `canonicalUnit`, sent with every preview and run read), the value comes back in that
unit and labelled as the module spelled it: a point CygNet reports in `second` reads as `s` for a module that declares `s`
(gap 62). Which spellings name one unit is CygNet's knowledge, so it is settled here; the shared input check above the Gateway
compares labels only and never learns a provider's spellings. A read that asks for no unit keeps the point's own, in this
adapter's names.

Capability claims follow the descriptor. CygNet history is not offered until the native client is validated, so its
`AdapterReadRules` entry has no `HistoryQuantities`; guided authoring's `CurrentValuesOnly` is derived from that rule.
Current and history reads take their budget from the operation's declared `Limits.TimeoutSeconds` (6 s).

Server read-source checks use the adapter-declared rules in `AdapterReadRules` rather than hard-coded ForeSite checks.

## Facility point catalog

The Server-authorized Gateway operation `catalog.facility-points` (contract `1.0`) returns PNT configuration
metadata for an imported `cygnet.facility` on the selected connection. The optional operation is advertised
by a catalog-capable CygNet backend. On Windows it requires the installed CygNet client and access to the
associated PNT service. The non-Windows backend omits the operation.

Invoke `POST /api/internal/v1/adapters/cygnet/reads/catalog.facility-points` using the standard registered-read
envelope and the Server credential. Pass the saved connection ID, revision and settings, resource kind
`cygnet.facility`, contract version `1.0`, and the same full facility tag in `externalId` and
`input.assetExternalId`. The adapter checks the connection's site.service and facility filter before calling PNT.

The response includes the original UDC, description and primary unit where supplied, and a normalized catalog
key such as `cygnet.udc.PRCASXIN`. A blank unit stays blank and a missing unit stays null. The adapter reads
up to 250 point records per call and marks the result truncated when PNT returns additional tags. The
native tag query is scoped to the facility and has no verified paging contract. Record lookup uses the
authorized facility tag. Catalog entries supply metadata only. Point mapping and value reads still follow
the existing logical-quantity allowlist.

The earlier POC recorded live PNT responses. The Gateway tests for this implementation use an offline backend
to cover service authorization, point scope, empty and truncated results, and malformed or mismatched responses.
The late-bound PNT bridge still needs a smoke test on a licensed Windows Gateway.

## Licensed CAS alarm evidence

CygNet advertises `alarms.active-point` (version `1.0`) for an alarm-capable backend.
Invoke `POST /api/internal/v1/adapters/cygnet/reads/alarms.active-point` using the standard
Server-authorized Gateway envelope with the saved connection, resource kind `cygnet.facility`, and
the complete facility tag in both `externalId` and `input.assetExternalId`. Supply a known point code
in `input.udc`, for example one returned by the facility point catalog.

The native adapter calls `GetAlarmsForPoints` for one point under the specified connection. It
checks the returned point code and the full facility scope, inspects up to 64 records, and returns
only the set alarms among those records. An incomplete scan supplies `truncated: true`. It keeps
the source clock fields and managed time kind without assigning a time zone and records the UTC
retrieval time independently. An old report time can belong to a set alarm. This read does not
expose acknowledgement, alarm history, or module bindings.

The automated tests exercise the registered Gateway endpoint with synthetic HTTP responses from the Provider
Simulator. The native POC is the basis for the late-bound call. Use the licensed Windows probe
below to check how the installed SDK represents matching tags and alarm times. Run it as the
Gateway's Windows identity.

Save a private request file with settings from the intended CygNet connection and one known point.
This example uses placeholder connection and point values.

```json
{
  "settings": { "domain": "1", "siteService": "SITE.UIS", "facilityFilter": "WELL_*" },
  "facilityId": "WELL_001",
  "udc": "POINT_001",
  "referenceReportedAt": "2026-11-10T09:30:00-06:00"
}
```

```pwsh
dotnet run --project tests/WellSiteAutoPilot.CygNetAdapterTests -c Release -- --alarm-probe PATH_TO_PRIVATE_REQUEST.json
```

The output counts set and cleared records, missing source times, and managed `DateTime.Kind` values.
It also counts matches of UDC, native tag equality, and the complete rendered
facility or full point tag independently. It omits settings, point values, point and facility
identifiers, and raw exception messages. The probe inspects up to 64 records, marks additional
records explicitly, and uses the shared CygNet call gate with a 15-second caller budget.
The alarm method is read-only and keeps its service slot while a timed-out native call is still running.

The optional `referenceReportedAt` is the same alarm’s report time from an independent source, with
its UTC offset. The probe compares the managed clock fields with both the reference UTC and displayed
clock fields without printing timestamps or assigning a time zone. Supply the full precision if
available. Omit the reference for a quiet point.

Run against a point with a known CAS alarm, a quiet point, and two authorized facilities with the
same UDC. Compare the report time convention with CygNet Explorer or managed API documentation. A
matching UDC alone cannot establish facility identity, an Unspecified time needs an independent time
reference, and an empty result only verifies that the read returned successfully. For live
acceptance, also invoke `alarms.active-point` through the Gateway for the same point and compare
the state and reported clock fields with CygNet Explorer. An unrecognized tag representation is
rejected rather than treated as a match.

## Sample modules

`modules/samples/cygnet/`: `pump-fillage-low-alert`, `pressure-differential-check`, `motor-load-check`
(current-data only, so the pressure check is a point-in-time casing/tubing differential). `pack-samples.ps1` publishes
and packs them with the CLI.

## Verification

- Offline: `dotnet run --project tests\WellSiteAutoPilot.CygNetAdapterTests` (descriptor, settings, point map,
  check, discovery/filter/truncation, reads, error redaction, the three modules).
- Live (CYG_DEMO, domain 27212, UIS), via a scratch harness over the real client and adapter: check Healthy;
  discovery of 2063 facilities in about 1.3 s; filter `RPOC_00*` gives 107; PumpFillage 99.67 % Good, casing/tubing
  pressure, RodLoad read; `pointMap` override honoured (RRLPFILCUR reads Uncertain, ConfigurableBit1).
- Not verified: Server import and shadow run of a CygNet module. The Aspire AppHost stalled at DCP start on this
  machine (the POC needed a local DCP pin) and the worker at that time only resolved built-in modules.

## Connection failures (verified live)

CygNet.API raises one `MessagingException` ("Failed to retrieve associated FAC service for [domain]site.service") for an unknown
domain, an unknown site.service and an unreachable directory service, so the adapter cannot tell them apart and reports all three
as `Unreachable` with one message naming the site.service and the checks to make (server running and reachable, domain registered
on the Gateway machine, site.service correct). Seen on this host: an unknown site fails in 0.1 s; an unregistered or unreachable
domain takes 10 to 21 s, longer than the 10 s test limit, so the test reports the domain-level connection error. The vendor text
stays in the inner exception. An account that CygNet refuses is still reported separately (`UnauthorizedAccessException`); that
case has not been reproduced live yet.

## Known limits

- All connections use the Gateway's Windows account, which needs a CygNet CAL.
- The CygNet API is synchronous; a timed-out read leaves a thread running (mitigated by client caching).
- Some demo points carry old timestamps; module `maximumAgeSeconds` must allow for that.

## Failure reasons, freshness and point mapping

- `CYGNET_POINT_NO_VALUE`: the point exists but never received a value (blank record, e.g. CYG_DEMO RPOC_00003).
  `CYGNET_VALUE_NOT_NUMERIC`: the point holds text or a state; map the quantity to a numeric point.
  `CYGNET_POINT_NOT_FOUND`: no such UDC on the facility. `CYGNET_BUSY`: earlier calls to the service are still hung.
- The connection test and discovery sample up to 3 facilities and report each quantity's data age, missing points and
  unmapped quantities. A `pointMap` entry that matches no sampled facility makes the test "needs attention".
  The discovery note is a warning (`UnavailableFields` is declared empty so import grouping is unaffected).
- **Recommended pattern for stale data:** read the age from the connection test, then set the module's
  `maximumAgeSeconds` just above it. Do not use years-long ages in production; point the connection at live points
  instead. On CYG_DEMO, RPOC_0001 has current fillage/rod load but 2023 pressures; RPOC_00001..3 are from 2020.
- CYG_DEMO has no motor-current point (only `RRLSPMAVG`, strokes per minute), so MotorAmps stays unmapped there.
- Bounded calls: one cached FAC and realtime client per domain/service; at most 4 concurrent CygNet calls per service,
  and a timed-out call keeps its slot until it returns, so a hung service cannot pile up threads.
- Discovery of more than 5000 facilities is reported incomplete with a warning; import is refused until the facility
  filter narrows it. External ids are `SITE.SERVICE::FACILITY`; bindings are per connection, so equal ids in other
  services or domains do not collide.