# Chief Solutions Architect Review: WellSite AutoPilot

- **Date:** 2026-11-30
- **Baseline:** `develop` @ `99843d14` (#784), 875 commits
- **Scope:** architecture, design and code quality, UI/UX, security, and gaps/improvements
- **Method:** five specialist reviews ran in parallel, each reading the code. I checked the key claims myself and combined the results here. Nothing was changed in source.

| # | Specialist report | Findings |
|---|---|---|
| 01 | [Architecture review](01-architecture-review.md) | 26 (1 Critical, 7 High, 15 Medium, 3 Low) |
| 02 | [Design & code-quality review](02-design-code-review.md) | 26 (7 High, 13 Medium, 6 Low) |
| 03 | [UI/UX review](03-ui-ux-review.md) | 27 (1 Critical, 4 High, 15 Medium, 7 Low) |
| 04 | [Security review](04-security-review.md) | 5 (3 High, 2 Medium) |
| 05 | [Gaps & improvements](05-gaps-improvements.md) | 30 gaps (3 Critical, 10 High), a 40-row coverage matrix, and 17 stale-doc items |

**Codebase size:** 551 C# source files (~87.5k lines), 194 TS/TSX files (~27k lines), 58 projects, 25 test projects (~27k lines), 12 ADRs and 5 CI workflows.

---

## 1. Where we stand today

**Verdict:** this is a credible **Shadow and Recommendation pilot for ForeSite** on a well-structured core. It is **not yet a production autonomous-control product**.

The foundations are better than average for this stage:
- CI enforces the layering.
- Failure codes come from a closed set.
- Messaging uses an outbox and inbox.
- The rules language is bounded.
- The design system has contrast tests.
- Windows sign-in is enforced with per-route permissions.
- The Autonomous control gate is careful (kill switch, policy, catalog, bounds, expiry, rate limit, single send, ambiguous-outcome handling).

The gaps are mostly in the areas that matter right before live writes:
- **Trust boundaries:** NATS, the module runtime and Gateway credentials.
- **Control-path recovery and ownership.**
- **Operations:** readiness, maintenance, backup and DR, retention, alerting.
- **Safety cues in the UI.**

### Scorecard (1 = absent, 5 = production-grade)

| Dimension | Score | Comment |
|---|---|---|
| Layering and dependency direction | 4 | Enforced in CI. `Program.cs` (2.5k lines, 123 endpoints) is the main blemish. |
| Domain model and invariants | 2 | Thin domain. State machines are duplicated across Application, Persistence and the UI. |
| Adapter framework and extensibility | 2 | Descriptor model is good, but registration is hard-coded, ForeSite/CygNet specifics leak into the core, and writes only reach the simulator. |
| Messaging and contracts | 3 | Outbox and inbox are solid. No subject authorization, unbounded streams, no dead letters, three contract versions in use. |
| Autonomous control safety | 3 | Gate is well designed. Missing stuck-action recovery, readback freshness checks, per-asset ownership and a readiness gate. |
| Security | 3 | Core API is good. SSRF/credential relay, self-approval of code modules, and a shared NATS token remain. |
| Observability and operations | 2 | OTel is wired, but readiness checks are empty, there are no product metrics, and no backup/DR, retention or maintenance mode. |
| Test strategy | 2 | Many checks, but console-style harnesses with no framework and no coverage. Critical control paths are tested only against a database. |
| UI/UX | 3 | Strong design system and accessibility base. Safety cues and queue scalability are weak. |
| Docs and requirements traceability | 2 | ADRs and baseline are out of step with the code. 16 broken links. Requirements have no IDs. |

---

## 2. Cross-cutting themes

Several specialists found the same problems on their own, which is strong evidence they are real.

| Theme | Linked findings | What it means |
|---|---|---|
| **T1. Messaging trust boundary** | ARCH-01, SEC-04, ARCH-15, GAP-07 | One shared NATS token, with no subject permissions, held by every service and by module code. Anyone holding it can forge execution results or run unapproved packages. Streams have no limits. |
| **T2. Module trust and isolation** | ARCH-02, SEC-03, GAP-13, DES-26 | Compiled modules run inside the worker process, with no signing, and one Engineer can upload and approve their own. |
| **T3. Gateway credential exposure (SSRF)** | SEC-01, SEC-02, GAP-17 | Users choose the hosts, so the Gateway's PetroVisor secret or Windows (NTLM) sign-in can be sent to an attacker's server. |
| **T4. Control-path correctness** | ARCH-03, DES-01, ARCH-04, DES-17 | Actions can get stuck in `Requested` and keep counting against the rate limit. Readback doesn't check freshness. The transitions have no fast unit tests. |
| **T5. Control ownership and readiness** | ARCH-05, GAP-02, GAP-03, ARCH-21, GAP-04 | Two logics can command the same well. Manual intervention is not detected. The gate doesn't check that the system is ready. There is no maintenance mode during upgrades. |
| **T6. Real provider writes** | ARCH-06, GAP-01, UX-08 | Command and readback only work against the simulator. The UI copy hard-codes "simulator in this build". |
| **T7. Safety cues in the UI** | UX-01, UX-02, UX-03, UX-06, UX-10, UX-15 | Activation always says "in shadow mode", even for Autonomous. Enabling autonomy is a plain Save. Kill-switch state isn't visible across the app. There is no explicit promotion path. |
| **T8. Provider leakage and adapter seams** | ARCH-07, ARCH-08, ARCH-09, GAP-18, GAP-19, GAP-28 | A new provider means changing the core. The simulator shows up in production. PetroVisor only does inventory. |
| **T9. Domain model and composition** | ARCH-10, ARCH-11, DES-07, DES-08, DES-09, ARCH-12 | Status rules are copied across layers. `Program.cs` is a god file. A legacy approval path remains. |
| **T10. Operations package** | GAP-05, GAP-06, GAP-07, GAP-08, GAP-09, ARCH-19, ARCH-20, GAP-25 | Health checks always pass. No product metrics, backup/DR, HA decision, retention, or operations guide. |
| **T11. Rules engine and units** | DES-03, DES-04, DES-05, DES-06, GAP-21 | Overflow escapes without an error code. Units are free text. The web UI's expression checker is a hand copy of the server's. |
| **T12. Test and CI quality** | DES-16, DES-18, DES-19, DES-20 | No test framework or coverage measurement. No OpenAPI breaking-change gate or format gate. |
| **T13. Docs and requirements drift** | ARCH-22, ARCH-23, GAP-27, UX-16 | README, roadmap and ADR-001/002 don't match the code. Requirements have no IDs. |

---

## 3. Prioritized roadmap

Priorities are set by risk to live wells first, then by product value.

### P0 — Before any real-provider (live-well) write is enabled

These are release blockers for Autonomous mode.

| # | Item | Findings | Effort |
|---|---|---|---|
| P0-1 | Fix the activation confirmation so it states the real mode, asset count and policy. Add explicit confirmation and a reason when enabling or widening the autonomy policy. | UX-01, UX-02, UX-09 | S |
| P0-2 | Give each service its own NATS credential (nkeys) with subject allow-lists. Tie results to their requests. Have the Server sign or confirm execution requests. Run each service under its own virtual account. | ARCH-01, SEC-04 | M |
| P0-3 | Pin ForeSite and PetroVisor hosts in Gateway configuration and require HTTPS. Scope default credentials and secrets to allowlisted URIs. | SEC-01, SEC-02 | M |
| P0-4 | Separation of duties for modules: a separate approve permission, no self-approval, and signatures on compiled packages. | SEC-03, GAP-13 (signing part) | M |
| P0-5 | Control-path recovery: a reconciler that moves stale `Requested` actions to `Ambiguous`, and cancellation before dispatch completes as `Blocked`. Check readback freshness. Add fast unit tests for every `ControlActionStatus` transition. | ARCH-03, DES-01, ARCH-04, DES-17 | M |
| P0-6 | Control ownership (one owner per asset, command and set point), detection of manual override, and a readiness check in the gate (`GATE_NOT_READY`) with real `/health/ready` checks. | ARCH-05, GAP-03, GAP-02, GAP-08 | L |
| P0-7 | CSRF protection: check `Origin` or `Sec-Fetch-Site`, or require a custom header, on every state-changing route. | SEC-05 | S |
| P0-8 | A global control-state indicator (Autonomous on/off, kill switch) in the header, with the mode visible everywhere. | UX-03, UX-06, UX-07 | S |

### P1 — Real control path and production readiness (next 1–2 releases)

| # | Item | Findings | Effort |
|---|---|---|---|
| P1-1 | Provider command and readback seam (`IAdapterCommandHandler`). Build a dry-run sink first, then ForeSite set-point writes behind per-connection enablement. Make the UI show where commands go, driven by the server. | ARCH-06, GAP-01, UX-08 | L |
| P1-2 | Run modules out of process (a child process per execution with a Job object, no credentials). | ARCH-02, GAP-13 | L |
| P1-3 | Maintenance mode and upgrade inhibit, a pre-upgrade `pg_dump`, a backup and restore runbook, and an HA/DR ADR with RPO and RTO. | ARCH-21, GAP-04, GAP-05, GAP-06, ARCH-20 | M |
| P1-4 | Retention: stream `MaxAge`/size limits, dead letters, `SKIP LOCKED` outbox with backoff and a parked state, and a table retention policy. | ARCH-15, ARCH-16, GAP-07 | M |
| P1-5 | Compliance-grade set-point audit: a read-only database role for audit, export, and per-asset change history. | GAP-10 | M |
| P1-6 | Product metrics (gate refusals, outbox lag, schedule lag, provider calls) and alert recipes. | ARCH-19, GAP-09, GAP-29 | M |
| P1-7 | Scalable queues: a flat queue of awaiting recommendations, server-side paging and filters for runs, recommendation de-duplication, and a "Promote to …" path with evidence. | UX-04, UX-05, UX-11, UX-15, GAP-22 | M |
| P1-8 | Fix the rules engine: overflow maps to `RULE_EXPRESSION_OVERFLOW`, a canonical unit registry, and the expression-function catalog served from the server. | DES-03, DES-04, GAP-21, DES-05 | M |

### P2 — Platform health and extensibility

| # | Item | Findings | Effort |
|---|---|---|---|
| P2-1 | Adapter plugin seam (`IAdapterModule`). Move provider schemas out of the core. Add a CI rule against provider identifiers in core code. Register the simulator only in development. | ARCH-07, ARCH-08, ARCH-09, ARCH-25, GAP-28 | L |
| P2-2 | Break up `Program.cs` into endpoint modules and DI extensions. Move state machines into Domain aggregates. Delete the legacy approval path. | ARCH-10, ARCH-11, DES-07, DES-08, DES-09 | L |
| P2-3 | Move tests to xUnit/MSTest, add Application unit tests with fakes, a coverage gate, an OpenAPI breaking-change check, and `dotnet format`/npm format gates. | DES-16, DES-18, DES-19, DES-20 | M |
| P2-4 | Messaging contract lifecycle (N and N-1 only): retire V1, use a generic JetStream consumer, and remove unused control contracts. | ARCH-13, ARCH-14, DES-14 | M |
| P2-5 | Typed options with `ValidateOnStart`, fail fast in Production, and log swallowed exceptions. | ARCH-26, DES-11, DES-13 | S |
| P2-6 | CygNet v2 continuation (own vocabulary, data groups, COM isolation) and PetroVisor read capability, or label PetroVisor "inventory preview". | GAP-18, GAP-19, GAP-20 | L |
| P2-7 | Frontend: model the authoring flow as a reducer or state machine, add one data layer, split localization by feature, and pause polling when the tab is hidden. | DES-21, DES-22, DES-23, UX-26 | M |

### P3 — Product completeness and governance

| # | Item | Findings |
|---|---|---|
| P3-1 | Decisions to make: Python worker (ship or defer), the WAMI timeline, licensing model, multi-site/Runtime Node topology, and a single-tenant statement. | GAP-11, GAP-12, GAP-14, GAP-15, GAP-16 |
| P3-2 | First-run checklist, one module-approval flow, guided Assign Logic, and a vocabulary sweep (Live/Active, run/execution, "Data source system"). | UX-12, UX-13, UX-14, UX-16, UX-17, UX-18 to UX-25 |
| P3-3 | Docs refresh: README, roadmap, baseline, ADR-001 (runtimes/providers), ADR-002 (PostgreSQL), fixing the 16 broken links, requirement IDs with traceability, and operator and author guides. | ARCH-22, ARCH-23, GAP-25, GAP-26, GAP-27 |
| P3-4 | Simulator fault injection, a pseudo-locale in CI, and a typed CygNet SDK facade. | GAP-24, GAP-30, DES-25 |

---

## 4. Quick wins (≤ 1 day each, high value)

1. Activation confirmation built from `selected.mode` (UX-01). The hard-coded "in shadow mode" is at `src\web\src\localization.ts:462`.
2. Block self-approval in the approval transaction: compare the actor with the uploader or submitter (SEC-03, first step).
3. `Origin`/`Sec-Fetch-Site` middleware for unsafe HTTP methods (SEC-05).
4. Stream `MaxAge` and size limits (ARCH-15, GAP-07).
5. Real `/health/ready` checks for Npgsql, NATS and JetStream (GAP-08).
6. Catch `OverflowException` at `RuleEvaluator.Evaluate` (DES-03).
7. Cancellation before dispatch → `Blocked` (DES-01).
8. Hide the simulator adapter outside development (ARCH-09, GAP-28).
9. Say "Showing latest 50" when the Runs limit is hit (UX-05, interim).
10. Fix the README "before feature implementation" line and the roadmap drift (GAP stale-docs list).

---

## 5. Decisions needed from the product owner and architects

1. **HA posture for V1:** single node with warm standby, or active/passive (ARCH-20, GAP-06).
2. **Python worker:** in V1 scope, or deferred (GAP-11, ARCH-22).
3. **First real write target and rollout:** ForeSite `SendSetPointsParamsForSingleWell` with per-connection enablement and a dry-run period (GAP-01).
4. **Module trust model:** declarative-only modules for customers, with compiled modules signed by Weatherford only (SEC-03, GAP-13).
5. **Database:** PostgreSQL-only, revising ADR-002, or database-neutral behind `IDistributedLock` (ARCH-23).
6. **Licensing and multi-site model** (GAP-14, GAP-15).

## 6. Notes on review confidence

- All reviews were done by reading the code. Nothing was built or run, and npm/NuGet dependencies were not scanned against vulnerability databases. A dependency scan and a review of the demo server's silent-upgrade script (`C:\Scripts\Update-WellSiteAutoPilot.ps1`, which is not in the repo) are still open.
- I checked the most serious claims against the code myself:
  - UX-01: `localization.ts:462`
  - ARCH-01/SEC-04: `InstallerSettings.cs:612` writes a single `authorization { token }`
  - SEC-03: `LogicModuleApprovalService` doesn't check the approver against the uploader
- Finding IDs are stable, so use them as backlog keys (e.g., a `review:SEC-03` label on GitHub issues).
