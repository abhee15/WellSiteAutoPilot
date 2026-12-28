# Adapters tab: each adapter's description

Status: built (supersedes the screen part of [adapter-capability-reference](../implementation/adapter-capability-reference.md)).

## Why it changed

The tab was built in November (#484, #485) as a reference to the Integration Gateway's typed adapter API: calls, synthetic
request and response JSON, field schemas and byte limits, by capability group. Since then ADR-013 made the adapter's
descriptor the only source of provider facts for authoring, the offline kit and execution, and the generated adapter file
(`adapter.json`, `modules/authoring/adapters`) became what a module is written against. The tab showed none of that: not the
asset types and their classes, which classes a reading applies to, reading families, attributes, setpoints, the description
version, external sources, commands, connection settings, the schedule floor, or what each read failure code means. Nothing
linked to it, and its audience (adapter developers) reads the code.

It is kept, not removed: there is no other place to see what an installed provider offers before connecting or authoring,
and with a new provider (ADR-013) that is the first question. It is reshaped so it shows the description itself.

## Shape

One adapter at a time (picker and refresh as before), with four parts:

| Part | Shows | Source |
| --- | --- | --- |
| Overview | Description; what it reads from (asset types, and the classification with its classes); whether modules can be written for it and against which description version; other sources a module can read; whether it can list what a system holds for import, and grouped by what; the connections that use it, linked | `adapter-operations`, `connections/adapters`, `connections` |
| Readings | The adapter's own reading groups; per reading its unit, the asset type and classes it applies to and, for history, its window and sample limits; reading families, attribute value examples and structured reads marked; adapter-wide notes for named points, setpoints and alarm counts. The Gateway's typed calls, contracts, examples and limits stay, folded under each group as "For adapter developers" | `adapter-operations` |
| Commands and setup | What it can write (command, quantity and unit, how the write is checked); a note that limits are set per connection; the settings a connection needs; the schedule floor when the adapter sets one | `connections/adapters`, `adapter-operations` |
| Failures | Each code a refused read can carry, the adapter's own first, then the platform's (marked "Any adapter"), with its meaning and what it does to a module input; any other code is a read that failed (ADR-014) | `adapter-operations` |

"Download adapter file" sits beside the picker for an adapter modules can be written for. It is
`GET /api/v1/connections/adapters/{adapterKey}/adapter-file`: the same generated stub a downloaded module project carries,
written from the installed descriptor, so a project can be started offline against what this deployment has installed.

A connection's details link to its adapter (`#connections/adapters:<key>`), and the address keeps the chosen adapter.

## Boundaries

- Metadata only. The page makes no provider read and shows no connection settings, secrets or asset identities. The
  connections that use an adapter (names and links) are the only saved records it names; the page already requires
  `connections.read`.
- One description, not a second registry. Readings come from the descriptor's read operations, which the read rules and the
  adapter file are derived from. CI holds them together: the made-up test adapter's end-to-end check compares the adapter
  file with the page's readings and classes, and the adapter file with the one a downloaded project carries.
- Health stays on the Status page. It belongs to a connection, not to adapter code.
- Provider-neutral. Nothing on the page names a provider; every word for an asset, class, reading, command or failure comes
  from the adapter.
- Each provider in its own shape. ForeSite (production optimization) and CygNet (SCADA) are built differently, so no part
  assumes one shape: reading groups, asset types and classes are the adapter's own; a column, fact or note shows only when the
  adapter has something for it (no Unit column for points with no declared unit, no History column for a group with no
  history read, no classification line for an asset type without one); and what a provider does not offer is said plainly
  ("It carries out no commands.") instead of leaving an empty slot.

## Checks

- `tests/WellSiteAutoPilot.AssetApiTests/TestBenchE2e.cs`: description facts, failure meanings, the adapter file download,
  readings and classes equal between page and file, project stub equal to the offered file, 404 for an adapter not installed.
- `tests/interaction/adapter-operations.test.tsx`: each part, partial failures, the address, search and refresh.
- `tests/interaction/adapter-reference-api.test.tsx`: the response's new facts are optional and refused when malformed.
- `npm run test:visual:adapter-operations`: Overview and Readings at phone to desktop widths.
