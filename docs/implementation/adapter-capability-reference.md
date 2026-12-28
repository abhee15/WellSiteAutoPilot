# Adapter capability reference

Tracking: #484. Supersedes the quantity-first Operations presentation in #485.

The screen describes code shipped in the installed adapters. Opening ForeSite requires neither a saved Connection nor
provider access. The authorization policy remains `connections.read`. It does not read Connection settings, browse Assets,
acquire data, or execute commands.

Since December 2026 the Adapters tab shows what a module can be written against (what the adapter reads from, the reads a
module can declare, and what a failed read does to an input); the capability contracts below are no longer on screen and are
read from the adapter code and this API. See [the Adapters tab design](../design/adapters-tab.md).

## Declaration and extension

`AdapterDescriptor` owns both its typed operation descriptors and versioned `OperationGroups`. A group is a semantic
capability (purpose and referenced operation keys); an operation declares a callable contract; quantities and fields
are details inside that contract. This is one catalog, not another registry. The generic UI renders the groups the
server projects. Adding a group for a future provider does not require a provider-specific page or application switch.

Only major-version-1 groups with complete, unique references to supported read operations are projected. Discovery,
commands, undeclared operations, duplicate group keys and unsupported group versions cannot manufacture capabilities.
Adapter-owned documentation records an exact typed API call, its provider API/field mapping, execution boundary and synthetic JSON examples.
Conformance checks deserialize examples into actual request/result types, check required fields and preserve payload
shapes. The frontend also rejects malformed examples, duplicate identities and missing/unsupported group references.

## ForeSite initial scope

| Capability | Operation / supported data | Explicit exclusions |
| --- | --- | --- |
| Surveillance data | The catalogued numeric surveillance fields (`ForeSiteSurveillanceCatalogue`) via the existing typed current provider, in ForeSite's default unit system, and the same fields as bounded history over a UTC `[start,end)` range (unknown source quality, truncation, trend unit checked against the catalogue; elapsed times converted from hours, counts unitless; a well that does not historize a field fails the read) | Non-numeric fields, arbitrary fields, well-test-derived telemetry |
| Well configuration data | Well details: name, WellType classification code, FacilityId, Field, Lease and optional PrincipalDeviceType | Engineering model files, complete provider DTO passthrough, writes, well tests |
| Card data | CURRENT/FULL surface cards, typed schema, paired arrays, capture times and source units | Downhole cards and unrestricted card payloads |

These are the implemented subset, not a promise to wrap the provider's entire API. Surveillance field variants share
one typed function and appear inside their capability. Well configuration is a distinct typed provider interface and
result; it is not discovery presented under another label.

## Well details boundary

`IAssetConfigurationProvider.ReadConfigurationAsync` receives an explicit source identity. The ForeSite implementation
uses authenticated GET `Wells/Well/{id}`, validates the returned Id, bounds the source body to 1 MiB (including chunked
responses), limits projected text fields and rejects malformed/duplicate fields or ambiguous timestamps. Unknown
provider properties never leave the adapter. Numeric identity/classification identifiers retain their exact text value.

`SourceChangedAtUtc` is the optional source ChangeDate normalized to UTC. Missing source time remains null.
`RetrievedAtUtc` is a separate retrieval fact. Configuration carries no invented telemetry quality or scan timestamp.
The Gateway configuration endpoint is ServerPolicy-only and reuses the existing revision-scoped cookie/Windows-auth
session, cancellation handling and six-second deadline. There is no public/browser configuration preview endpoint.

## Adapter contracts and module consumption

The API tab documents the typed adapter interface **inside the Integration Gateway**. Current scalar inputs and
reviewed V2 structured-card inputs can be supplied by the authorized runtime today. Adapter history/configuration
reads do not imply that corresponding hosted-module input bindings exist. The page states this distinction in its
overview and examples. A future module authoring workflow must consume the same versioned catalog and add governed
bindings; modules never gain direct provider/Gateway access or receive Connection settings/credentials.

CygNet publishes surveillance and only the history supported by its installed backend. Simulated history is identified;
native history activation remains separate from Sri’s local native probe. PetroVisor has no invented data reads, and
WAMI is not invented in the registry. Each provider can implement different capability families.

## Read failure meanings

A refused read carries the adapter's own failure code. Live preview, the compatibility check and runs never act on a provider's
code by name: the descriptor's `ReadFailures` lists the codes the adapter uses, each with what it means for a module input
(`AdapterReadFailures` in Integration.Contracts):

- **NoValue:** the provider serves the reading for this object but has no value now. An optional input is left out and a rule's
  `hasValue` decides; the compatibility check shows **Missing**.
- **InvalidValue:** the provider returned a value that cannot be used. The check shows **Rejected**; a run fails.
- **NotServed:** the provider does not serve the reading for this object. The check shows **Unsupported**.

The platform's own input codes (`EXECUTION_INPUT_WELL_TEST_MISSING`, `EXECUTION_INPUT_SETPOINT_MISSING`,
`EXECUTION_INPUT_HISTORY_EMPTY`, `EXECUTION_INPUT_WELL_TEST_NOT_VALID`) mean the same from every adapter and are never declared
again. A code nobody declares is a read that failed, so an undeclared "no value" fails a run rather than hiding a broken read.
The Gateway refuses a descriptor that declares a malformed, duplicate or platform code, or more than 32 codes.

In a run the Server decides the meaning, from the descriptions it already reads, and tells the worker only whether the refusal
means "no value"; the worker reports that as `FailureKind.NotFound`, which is all the engine may leave an optional input out on.
When the descriptions cannot be read only the platform codes are known, which can hold a run back but never lets a bad read
through. The meanings change what a check reports, not what a module is written against, so they are not part of the
description version. The CI test bench adapter declares its own codes and proves both paths end to end.

## Current values snapshot

Live preview's **Current values** source lists every named current reading of the draft's asset type (a description's current
reads with a quantity and no pattern) and what the chosen object returns for each now. The Server asks the Gateway's
`POST /adapters/{adapterKey}/current-snapshot` with the object, its resource kind and up to 64 readings at a time; the Gateway
refuses any reading the description does not name as a current reading of that asset type, so the route cannot reach anything
else. An adapter that reads values together (ForeSite reads one well status document) registers `CurrentSnapshot` on its
`AdapterRegistration`, and the Gateway checks its answer covers exactly the requested readings of the same object. Every other
adapter with a current read is read one value at a time, six at once, each within its operation's timeout, and each result is
reported as `Observed`, `UnitMismatch` (the unit differs from the declared one), `NoValue`, `Invalid` or `NotServed` by the
adapter's declared read failure meanings, or `Unavailable`. A reading that returns a value is evidence it is served, not proof
it applies to the object, so the preview says so. An adapter with no current read answers 404 and the source is not offered.

## Validation

Provider tests use source-shaped/synthetic fixtures; Gateway HTTP tests prove service-caller authorization and exact
provider routing against the simulator. Browser tests exercise the real capability UI with synthetic descriptors at
desktop, tablet and 320/390px phone widths. These checks are not live ForeSite/CygNet validation. Sri owns local
provider validation; installing licensed CygNet libraries in hosted CI is not a merge requirement.
