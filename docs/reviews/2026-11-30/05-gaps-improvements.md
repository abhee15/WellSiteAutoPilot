# 05 — Product/solution gaps and improvements

Review date: 2026-11-30 · Branch `architecture-review` = `develop` @ `99843d14` (#784) · Reviewer: gaps and improvements specialist.
Scope: the requirements, roadmap, ADRs and plans under `docs\` compared with the code under `src\`, `tools\`, `installer\` and `modules\`, plus the CygNet v2 research in `D:\WellSiteAutoPilot\adapter-research\cygnet-v2` (docs 00–22). The review is read-only. Nothing was built or run. All evidence comes from reading files.

---

## 1. Executive summary

WellSite AutoPilot is now a **credible Shadow/Recommendation pilot platform for ForeSite**. The supporting pieces are mature: grant-based RBAC with asset scope, assets and asset types, connections with discovery and import, a module catalog with package upload, approval and Object Store distribution, a .NET package host, a declarative rules engine, guided authoring with live preview, configured logic with revisions and schedules, JetStream outbox and consumers, recommendations, a governed control gate with kill switch, readback and an ambiguous-dispatch state, SignalR change signals, OpenTelemetry, and an NSIS/bootstrapper installer that handles HTTPS, service accounts and migrations.

It is **not yet a production autonomous-control product**. Five gaps matter most:

1. **Real control does not exist yet.** Every real adapter is read-only. The gateway accepts commands only for `simulator`. ADR-011 makes CygNet read-only, and ForeSite set-point writes depend on an unapproved design (`provider-command-seam.md`, §9). Autonomous mode works end to end against the simulator only.
2. **Locked requirements are not implemented**:
   - The Python logic runtime is a no-op `main.py`.
   - WAMI is absent from `develop`: there is no project, adapter or simulator.
   - Manual intervention and control ownership have no code.
   - "Autonomous inhibited when persistence/messaging/provider readiness is unavailable" is not implemented. ADR-009 is still *Proposed*, and the control gate checks neither database, NATS nor provider health.
3. **There is no operations story beyond install and upgrade**:
   - No maintenance mode.
   - No backup or restore, no HA/DR, and no data retention. JetStream streams have no `MaxAge`/`MaxBytes`, and nothing purges PostgreSQL tables.
   - No licensing and no multi-site model.
   - Health endpoints on the Server and Gateway register **no checks**, so `/health/ready` is always green.
4. **Set-point audit is good inside the app but not compliance-grade.** Audit is not immutable at the database level. There is no export, reading it is limited to administrators, and no retention or legal-hold policy exists.
5. **The documentation is significantly stale and contradictory**:
   - The root README says "before feature implementation".
   - The roadmap lists SignalR and OTel as missing, but both are built.
   - Several "no code accompanies this document" designs now have code.
   - 16 cross-references point at documents that are not on `develop`.
   - The requirements baseline is an index with no detailed requirements behind it.

Adapter maturity, against the ForeSite reference:

| Adapter | Status | Notes |
| --- | --- | --- |
| ForeSite | Reference adapter, rich reads | Discovery, current, history, configuration, alarms, daily, well tests, saved set-points, surface cards. No writes, no downhole cards, no model files. |
| CygNet (`cygnet-com`) | Mid-redesign (v2) | Connection, discovery and import are live-proven. Current, history, alarms and point catalog exist. Its own vocabulary, data groups, daily, cards, COM isolation and per-connection identity are not done. |
| PetroVisor | Discovery-only proof of concept | Entity inventory and a test. No data reads. Its secret is set by registry instructions. |
| WAMI | Missing on `develop` | The architecture baseline names it as a core Gateway adapter. |

Recommended focus: close the **trust and operations gaps** first: real health checks, the ADR-009 readiness gate, retention, a backup runbook, and refreshed docs. Most of these are small or medium effort. In parallel, take the **command-seam decision** (owner §9 items) to unblock ForeSite set-point writes. Python, WAMI, HA and licensing are strategic tracks that need explicit go or defer decisions before V1 scope is frozen.

---

## 2. Capability coverage matrix

Legend: **Implemented** = built, wired and tested on `develop` · **Partial** = built with material limits · **Stub-only** = scaffolding or contracts with no working behaviour · **Missing** = no code.

### 2.1 Locked cross-cutting decisions (`docs\requirements\requirements-baseline.md`)

| Requirement | Status | Evidence |
| --- | --- | --- |
| On-prem, no runtime Internet dependency | Implemented | Bundled NATS (`src\infrastructure\WellSiteAutoPilot.NatsHost`). OTLP export is opt-in (`docs\architecture\telemetry.md`). |
| Shadow / Recommendation / Autonomous modes | Partial | Modes reach every execution (`docs\architecture\execution-modes.md`). Autonomous is gated (`AutonomousControlService.cs`). The only working sink is the simulator. |
| New configurations default to Shadow | Implemented | `execution-modes.md`. Mode-safety tests (`tests\WellSiteAutoPilot.ExecutionModeSafetyTests`). |
| Logic Modules provider-neutral, **Python or C#** | Partial | C# (and declarative/rules packages) run in `DotNetModulePackageHost.cs`. The Python worker (`src\workers\python\...\main.py`, 27 lines) only waits for SIGTERM. `modules\authoring\README.md`: "Python remains offline-only". |
| Customer-extensible asset types | Implemented | `/asset-types` CRUD (`Program.cs` lines 626–698). |
| Modules emit semantic requirements and ControlIntent; the platform owns ControlAction | Implemented (simulator) | `ModuleCommandDeclarations.cs`, `ControlTargets.cs`, gate codes in `AutonomousControlService.cs`. |
| WAMI over CoreWCF/net.tcp | Missing | No WAMI project in `src\integration`. Only a comment in `ForeSiteAdapter.cs` and `LogicProviderDependency.cs`. The PoC lives on the `feature/poc-wami-provider` branch, which is not on `develop`. |
| CygNet authoritative, non-invasive (ADR-005/011) | Implemented (read) | Read-only allow-list (ADR-011). Dynamic load of the installed API (`CygNetInstallLocator.cs`). |
| PostgreSQL system of record | Implemented | 42 EF migrations in `src\persistence\...\Migrations`. |
| NATS + JetStream durable work | Implemented | `JetStreamTopology.cs`, outbox and consumers. Dispatch tests run in CI against real NATS (gap register #8). |
| **Autonomous inhibited when persistence/messaging/provider readiness is unavailable** | Missing | The gate checks the kill switch, policy, bounds, rate and target only (`AutonomousControlService.cs:115-160`). ADR-009 is *Proposed*. `PlatformInformationService` always reports the Server as Healthy. |
| **Manual intervention / control ownership first-class** | Missing | No ownership, manual-override or hand-off concept anywhere in `src\`. |
| Responsive, localization-ready UI | Partial | Message keys and a `t()` function exist (`src\web\src\localization.ts`), but English is the only locale. Responsive widths are tested (`adapter-capability-reference.md`). |
| OpenAPI and generated TS clients | Implemented | Swashbuckle. `src\web\src\api\generated` is produced at build. |
| NSIS installer with .NET bootstrapper | Implemented | `installer\nsis\WellSiteAutoPilot.nsi`, `tools\WellSiteAutoPilot.Bootstrapper` (~2,000 LOC). |

### 2.2 Baseline sections 1–11 and roadmap capability areas

| # | Capability area | Status | Evidence / remarks |
| --- | --- | --- | --- |
| 1 | Product scope, modes, safety | Partial | Kill switch, deployment switch and per-config policy exist. Maintenance mode and readiness gate are missing. |
| 2 | Assets, asset types, views, hierarchy | Implemented | Assets, children, search, views, source endpoints. CygNet relative-facility hierarchy is not built (master plan J1–J3). |
| 3 | Module definition and onboarding | Implemented / Partial | Upload `/logic-modules/packages`, approve/retire, `package-state`, Object Store publication (ADR-007). **Signatures are not verified**: `TrustedPublisher` and `SignatureInvalid` are enum values only (`LogicModuleValues.cs`). |
| 3a | Rules engine | Implemented | `Application\Logic\Rules\RulesEngine.cs` (966 LOC), expressions, templates, diagnostics, preview, live preview. |
| 3b | Guided authoring | Partial | DB-backed drafts (`GuidedModuleDraftRepository`), samples, previews, submissions. No AppContainer/Job-object isolation code on `develop` (gap register #9 is on a branch only). No V3 multi-provider roles. |
| 4 | Configuring logic: inputs, set points, schedules | Implemented / Partial | Revisions, validate/activate, input resolution, schedule pause/resume/edit. Scheduler fairness, jitter, time zones and blackout windows are not done (master plan F4–F6). |
| 5 | Execution runtime | Partial | .NET worker loads packages in an `AssemblyLoadContext`, and the code itself says "not an arbitrary-code sandbox" (`DotNetModulePackageHost.cs:11`). Python runtime is a stub. There is no run replay. |
| 5a | Recommendations lifecycle | Partial | Inbox, decision, expiry/staleness gate. No supersede, de-duplication or notifications (E8). |
| 5b | Control path (ControlAction, readback, ambiguous) | Partial | Fully modelled. The provider sink exists (`GatewayControlCommandSink.cs`), but the Gateway `/command` route serves only `simulator` (`IntegrationGateway\Program.cs`, `CommandAdapter`). |
| 6 | Security: authN/authZ, entitlements | Implemented / Partial | Negotiate, grants, roles, directory groups, scoped grants. Real-browser Negotiate verification (#92) is still noted as a gate. DB password is stored in plaintext in an ACL'd file (`installer\README.md`, "Known limits"). |
| 7 | Integrations / provider architecture | Partial | Adapter catalog, descriptors, operation groups, read rules, connection monitor. The rules are still a static `AdapterReadRules` table referenced by 36 files (CygNet v2 doc 22, item 20.2). |
| 8 | Engineering data, UOM, quality, time | Partial | Units are compared for equality only (`GATE_UNIT_MISMATCH`). There is no conversion library (`UnitConver*`/UnitsNet: 0 hits). Freshness and quality exist per adapter. |
| 9 | UI/UX, responsiveness, localization | Implemented / Partial | 75+ views, SignalR live updates (`src\web\src\live`), Activity, Status, Schedules pages. English only. No notification centre (I4). |
| 10 | Deployment, installer, Runtime Node, upgrades | Partial | Install and upgrade with migrate-before-start, restart-on-failure, HTTPS, firewall, gMSA. The installer README still says the pipeline "will be introduced". The Python worker is copied but no service is registered (`Bootstrapper\Program.cs:11-14`). No maintenance mode on upgrade, no backup, no rollback. |
| 11a | Persistence | Implemented | EF Core. Migrator separate from startup (ADR-002). |
| 11b | Audit | Partial | `audit.audit_events` is written widely. `GET /security/audit-events` is limited to administrators (slice 1). Activity page exists. No export, no immutability, no slice 2 (asset-scoped readers). |
| 11c | Observability | Partial | Shared OTel (`WellSiteAutoPilot.Telemetry`), traceparent through NATS. Only 2 custom counters (`ExecutionResultDiagnostics.cs`). No Npgsql spans. Health checks are empty on the Server and Gateway. |
| 11d | Retention and backup | Missing | No purge or retention code. No `pg_dump`/backup in the installer or docs. JetStream streams are unbounded. |
| — | Readiness model (ADR-009) | Missing | ADR *Proposed*. No read model, no maintenance input. |
| — | Licensing status | Missing | No licensing code (all "licence" hits are CygNet account messages). Listed in the architecture baseline and ADR-009. |
| — | Live updates (ADR-008) | Implemented | `ChangesHub.cs`, `ChangeConnectionMonitor.cs`, web `signalrConnection.ts`. The ADR still says *Proposed* and that it waits on #92. |
| — | Telemetry (roadmap gap 6) | Implemented | `telemetry.md`. Roadmap still lists it as missing. |
| — | Multi-instance / HA | Stub-only | Advisory locks and leased connection checks allow sharing, but SignalR has no backplane (I7), the change seam is in-process, and NATS runs as a single server. |
| — | Multi-tenant | Missing | Single organisation per deployment. No tenant identifier. Isolation is by asset-scoped grants only. |

---

## 3. Adapter capabilities: ForeSite parity, CygNet v2, PetroVisor, WAMI

### 3.1 Parity table (ForeSite = reference)

| Capability | ForeSite | CygNet (`cygnet-com`) | PetroVisor | WAMI | Simulator |
| --- | --- | --- | --- | --- | --- |
| Connection test, staged reasons | Yes | Yes; staged codes in progress (v2 doc 22 §2c) | Yes | — | Yes |
| Asset discovery and import | Yes | Yes, live-proven on RPOC_0001 (#781, #784) | Yes (entities, no hierarchy) | — | Yes |
| Current data | Yes (surveillance catalogue) | Yes, but only 4 default UDCs; MotorAmps unmapped; `CygNetQuantities` borrowed from ForeSite vocabulary | **No** | — | Yes |
| History | Yes (bounded range) | Yes, backend-dependent (VHS) | No | — | No |
| Alarms | Yes (active well alarms) | Yes (active point alarms) | No | — | No |
| Configuration / well details | Yes | No | No | — | No |
| Daily averages / production days | Yes | No (v2 phase 5) | No | — | No |
| Well tests | Yes (latest) | No (not established by POCs) | No | — | No |
| Surface cards | Yes (current/full); downhole excluded | No | No | — | No |
| Set-points (read) | Yes (saved set-points) | No (DDS SetPoints/CtrlParms mapping open, P162) | No | — | No |
| Point/catalog discovery for authoring | Partial (fixed catalogue) | Point catalog extension read; catalog quantity model not started (v2 17.4) | No | — | — |
| Calculation (`ProviderCapabilityKind.Calculation`) | — | — | — | **Missing**; no implementer of this kind exists | — |
| **Command (write) + verification** | **No** (design L2 not started) | **No** (ADR-011 forbids) | No | — | **Yes** |
| Per-connection identity | No, one Gateway account | No, one Gateway account and licence (gap 17) | Gateway client credentials in service registry environment | — | n/a |
| Provider health on `/integrations` | No | No | No | — | Yes (only provider reported) |
| Process isolation of vendor libs | n/a (HTTP) | **No**: CygNet COM/.NET API runs in the Gateway process (v2 doc 21 "Next" #4) | SDK in-process | — | n/a |

### 3.2 CygNet v2 status (from `adapter-research\cygnet-v2` docs 18, 21, 22)

- **Done:**
  - #774 history read rules
  - #775 read-only allow-list and ADR-011
  - #779 ForeSite golden test
  - #780 key rename to `cygnet-com`
  - #781 domain-wide connection
  - #782 domain suggestions (ADR-012)
  - #784 per-system asset nouns
- **Not done:**
  - Plan 20.2/20.3: rules move next to each adapter, and the static `AdapterReadRules` table is deleted.
  - Plan 20.4: own CygNet vocabulary.
  - 17.2: shared provider-model library extraction.
  - 17.3: connection v2 ADR, UI and installer text (in progress).
  - 17.4: catalog quantity model and authoring on facility points.
  - Data groups, alarms/daily/cards with reference LMs, COM isolation in a worker process, per-run read budget.
- **Deferred:** provider-level module binding (doc 21).
- **Open review nits from #782:** the registry scan is limited to `S-1-5-21` SIDs, and one unreadable key aborts the hive scan.
- **Doc conflict:** the in-repo `docs\architecture\cygnet-wami-integration-research.md` and the roadmap target "CygNet 9.7+ via the **Bridge API**". The implemented and planned v2 transport is the installed **COM/managed API** in-process. No ADR records this pivot.

### 3.3 PetroVisor maturity

`PetroVisorAdapter.cs` (243 LOC) declares only `AssetDiscovery`. Its own summary says: "no source hierarchy, signal catalog, ingestion, or SCADA control". Signals and time-series reads, entity hierarchy, operation descriptors, live validation and tests against a real workspace are all missing. `docs\development\petrovisor-adapter-poc.md` still says "research / design only … no runtime changes", which contradicts the shipped adapter. The client secret is set by hand in the service registry environment, and re-running the installer wipes it (`installer\README.md`).

---

## 4. Gaps table

| ID | Severity | Area | Evidence | Impact | Recommendation | Effort |
| --- | --- | --- | --- | --- | --- | --- |
| GAP-01 | Critical | Control / providers | Gateway `/adapters/{key}/command` serves only `simulator` (`IntegrationGateway\Program.cs`, `CommandAdapter`). ADR-011 makes CygNet read-only. `provider-command-seam.md` status: proposed, owner §9 decisions open. | Recommendation and Autonomous never change a real well. This is the core product promise. | Get the owner decisions on §9 now. Build the dry-run provider sink first ("would-write vs current"), then ForeSite `SendSetPointsParamsForSingleWell` behind per-connection opt-in. CygNet commands come after a write ADR that supersedes ADR-011 for an explicit allow-list. | L |
| GAP-02 | Critical | Safety / readiness | ADR-009 *Proposed*. Gate checks contain no DB, NATS or provider readiness (`AutonomousControlService.cs` gate codes 13–51). `PlatformInformationService` hard-codes Server = Healthy. Violates the locked requirement "Autonomous control is inhibited when … readiness is unavailable". | Control can be attempted while a dependency is degraded. Status pages can show green while broken. | Approve ADR-009. Implement the read model with timestamped checks. Add a `GATE_NOT_READY` refusal and a capability-scoped readiness endpoint. Unknown or stale evidence fails closed. | M |
| GAP-03 | Critical | Control / manual intervention | No ownership, manual-override or hand-off code in `src\` (locked decision: "Manual intervention/control ownership is first-class"). | WSA may fight an operator or a local controller change once real writes exist. A safety and liability issue. | Design control ownership before GAP-01 ships: per-asset "manual / WSA" ownership, detection of out-of-band set-point changes via readback drift, and auto-suspend of autonomy. Add it to the command-seam ADR. | M |
| GAP-04 | High | Operations / maintenance | No maintenance mode (only 2 unrelated `Maintenance` hits). ADR-002 "Upgrade behavior" and the architecture baseline require upgrades to enter Maintenance/Control Inhibit. The bootstrapper stops services without draining. | An upgrade can interrupt in-flight control actions and leave them ambiguous. Not compliant with ADR-002. | Add a maintenance state (ADR-009 §3) with an audited admin command. The bootstrapper enters it, waits for drain, then stops services. Readiness reports it. | M |
| GAP-05 | High | Operations / backup and DR | 0 hits for backup/`pg_dump`. The installer assumes an existing PostgreSQL. ADR-002 pre-release exception explicitly defers backup. ADR-007 relies on "backup of the database includes every package". | No restore path for configuration, audit or module packages. No RPO/RTO. | Before the release branch: pre-upgrade `pg_dump` in the bootstrapper (opt-out), a documented backup and restore runbook (DB plus `%ProgramData%` settings and keys plus the NATS store), and a tested restore in CI. | M |
| GAP-06 | High | Operations / HA | Single Server/Gateway/Worker/NATS on one node. SignalR has no backplane (master plan I7). The change seam is in-process. No NATS cluster config. No HA doc. | One host failure stops monitoring and all control. Acceptable for pilot only if stated. | Write an HA/DR position ADR: V1 = single node with warm standby and restore, or active/passive. Document RPO/RTO. If multi-instance is wanted, add a NATS-based change fan-out and a 3-node JetStream cluster. | L |
| GAP-07 | High | Data retention | `JetStreamTopology.cs` streams have no `MaxAge`/`MaxBytes`. No purge job for executions, recommendations, control actions, audit or drafts (master plan H6 "Not started"; ADR-010 "Confirm retention"). `configured-shadow-workflow.md` notes executions are idempotency receipts. | Unbounded disk growth on the Runtime Node (15 s schedules × wells). Eventual outage. No compliance retention policy. | Set stream limits (`MaxAge` = days, discard old) now. Define a per-table retention policy that keeps audit and control longer. Add a purge hosted service that respects idempotency windows. Make retention configurable. | M |
| GAP-08 | High | Monitoring | `AddHealthChecks()` with **no checks** in the Server (`Program.cs:77`) and Gateway, so `/health/ready` is always 200. Only the worker checks the broker. Gateway `/integrations` reports the simulator only. | Load balancers, installers and operators cannot detect DB, NATS or provider loss. The Status page shows false greens. | Register checks for Npgsql, NATS, JetStream stream presence, the Object Store bucket and the outbox lag threshold. The Gateway checks the CygNet runtime presence. Feed them into ADR-009. | S |
| GAP-09 | High | Monitoring / alerting | No alert rules, notification channels or metrics for schedule lag, gate refusals, outbox age, provider errors (master plan H4 and I4 "Not started"). Logs go only to the Windows Event Log (default host). | Silent failure of autonomous loops. Operators learn from users. | Add product meters (`wsa.schedule.lag`, `wsa.gate.refusals{code}`, `wsa.outbox.age`, `wsa.provider.call{adapter,outcome}`). Provide an optional Prometheus/OTLP recipe and a default alert pack. Add an in-app notification centre (I4). | M |
| GAP-10 | High | Audit / compliance (set-points) | Audit is written to `audit.audit_events` with no DB-level immutability (no trigger or REVOKE found). The read API is admin-only (slice 1). No export. Slice 2 (asset-scoped `audit.read`) is open. Master plan E10 "Audit trail and export for every gate decision: Not started". | Set-point and control changes cannot be evidenced to auditors or regulators. Rows can be modified by a DB owner. | Revoke UPDATE/DELETE on audit tables for the runtime role. Add an optional hash chain. Add CSV/JSON export with filters. Ship slice 2. Add a per-asset "set-point change history" view joining ControlAction, readback and operator notes. | M |
| GAP-11 | High | Execution runtime (Python) | `src\workers\python\...\main.py` is a no-op. No Python service in the bootstrapper. The NSIS installer copies files to `Workers\Python` anyway. Roadmap step 6 is not done. | Locked requirement "Python or C#" unmet. Authors with Python code cannot run in Shadow. | Decide: V1 includes Python (subprocess host using the same loader and cache) or explicitly defer it in the requirements. Stop shipping the unused worker files until then. | L |
| GAP-12 | High | Integrations (WAMI) | No WAMI adapter, simulator or capability implementer on `develop`. The architecture baseline lists the "WAMI adapter" as a Gateway responsibility. The PoC branch has not landed (gap register #14/#15, master plan C2–C4). | Engineering calculations (nodal/IPR) are unavailable to modules. Calculation-driven optimisation is impossible. | Land the WAMI provider as a `Calculation` capability adapter behind a feature flag, with manifest V3 provider roles. Get the owner decisions on DLL redistribution and identity (C5/C6). | L |
| GAP-13 | High | Module trust / isolation | Trust states `TrustedPublisher`/`SignatureInvalid` exist but no signature verification. The .NET host loads approved code in-process ("not an arbitrary-code sandbox"). Authoring build isolation (AppContainer/Job object) is not on `develop`. | A malicious or buggy approved module runs with worker privileges next to provider credentials' consumers. | Sign packages (publisher certificates, verify on upload and load). Run modules in a per-execution child process with a Job object (memory, CPU, time) and least-privilege account. | L |
| GAP-14 | Medium | Licensing | No licensing code. The architecture baseline ("licensing status") and ADR-009 (licensing as a readiness check) expect it. ForeSite `AutonomousControl` feature licensing is an open question (`provider-command-seam.md` §9.8). | No commercial enforcement or entitlement visibility. Possible ForeSite licence violation when writing. | Define a licence model (offline signed file: sites, well count, modes, adapters). Report it in readiness. Gate Autonomous on it. | M |
| GAP-15 | Medium | Multi-site / Runtime Node | No site or Runtime Node concept. One deployment = one node. Requirements section 10 names "Runtime Node". | Customers with several fields need separate installs, separate admin, no roll-up. | Write an ADR: V1 = one node per site with central reporting later, or a hub with nodes. At minimum, document the per-site deployment and how to name and route connections. | M |
| GAP-16 | Medium | Multi-tenant / multi-user | No tenant id. Concurrency is protected for asset views and revisions (`expectedRevision`), and EF concurrency tokens are absent elsewhere. Asset-scoped grants give multi-user isolation. | Fine for single-customer on-prem. A hosted or multi-tenant offer would need rework. | Record a "single-tenant per deployment" decision explicitly. Audit remaining write paths for optimistic concurrency (connections, policies, command catalog). | S |
| GAP-17 | Medium | Secrets / identity | DB password is stored in plaintext in an ACL'd settings file ("Known limits"). The PetroVisor secret is in the service registry environment and wiped on reinstall. One Gateway account and licence serves all CygNet and ForeSite connections (gap register #17). | Credential exposure. Re-install breaks PetroVisor. No least privilege per site. | Use DPAPI-protected settings for all secrets via the bootstrapper (`--petrovisor-client-secret`). Plan per-connection identities (gMSA per connection or a credential vault). | M |
| GAP-18 | Medium | CygNet adapter | Static `AdapterReadRules` (36 referencing files). Borrowed `CygNetQuantities`. COM in the Gateway process. 4 default UDCs. No data groups, daily, cards or set-point reads. Relative facilities not resolved (J1). | CygNet modules are limited to a few quantities. A CygNet COM fault can take down the Gateway for every provider. | Follow v2 plan order: registration seam for per-adapter rules, then own vocabulary, catalog quantity model, then COM isolation in a worker process (raise its priority because of the blast radius). | L |
| GAP-19 | Medium | PetroVisor adapter | Discovery only. No reads, no hierarchy, no live validation. | PetroVisor connections import entities that no module can use. | Either label it "inventory only (preview)" in the UI catalogue or add signal/time-series reads with descriptors and the golden test. | M |
| GAP-20 | Medium | ForeSite parity | No writes. Downhole cards and model files excluded (B2). Many wells lack fillage (gap register #18). No adapter declares a minimum schedule (master plan L6). | Optimisation modules needing downhole or model data cannot be authored. | Add declared minimum cadence per adapter. Add model-file read for WAMI. Prioritise read gaps by the reference module list. | M |
| GAP-21 | Medium | Engineering data / UOM | Units are matched by string. No conversion (0 hits). Data-quality layer recommended (master plan rec. 5) but not built. | Cross-provider modules fail on unit mismatches. Risk of wrong set-point magnitude if units are aliased. | Add a canonical unit registry with conversion at the adapter boundary. Keep the gate's strict unit check. | M |
| GAP-22 | Medium | Recommendations lifecycle | No supersede, de-duplication or notifications (E8). No promotion evidence (E9, rec. 2). | Inbox noise. No evidence base to justify moving a configuration to Autonomous. | Add de-duplication by (config, asset, command). Supersede older pending items. Add a promotion scorecard (agreement, acceptance, false alerts). | M |
| GAP-23 | Medium | Scheduler at scale | Due-based selection, jitter, overlap skips and lag metric are still open (master plan L1/F4/F5). | Lag and overlap at 15 s cadence across many wells. | Implement due-based paging with jitter and recorded skips. Expose the lag metric (feeds GAP-09). | M |
| GAP-24 | Medium | Python/Simulator/WAMI test fidelity | ADR-003 promises CygNet and WAMI simulation with scenarios. The simulator has 4 files and no WAMI. | No CI coverage of calculation paths or ambiguous provider behaviour. | Extend the simulator with fault-injection scenarios (timeouts, ambiguous sends). Add a WAMI stub when GAP-12 starts. | M |
| GAP-25 | Medium | Documentation for operators | `control-operator-runbook.md` exists. No install/upgrade/backup/restore/monitoring operations guide beyond `installer\README.md`. No troubleshooting guide for health or reason codes. | Customer IT cannot operate the system without engineering help. | Write an Operations Guide covering install, upgrade, backup and restore, certificates, service accounts, health, logs and alerts, retention, and kill switch. | M |
| GAP-26 | Medium | Documentation for authors | `modules\authoring\README.md` and `contract-v1.md` cover a ForeSite kit. No author guide for the rules engine functions, inputs and set points, CygNet authoring, testing or promotion. | Authors depend on the UI alone. Slow onboarding. | Write an author guide generated in part from `GuidedRulesFunctionResponse` and the adapter operation catalog. | M |
| GAP-27 | Medium | Requirements traceability | `requirements-baseline.md` is an 11-section index. "Detailed requirements will be split into focused documents." None exist. | This review and future ones cannot trace tests to requirements. Scope disputes. | Write the 11 focused requirement docs with IDs. Link tests and ADRs to the IDs. | M |
| GAP-28 | Low | Simulator in production catalog | `AdapterCatalog` always registers `simulator` with Command capability. `Control:Providers:AllowedAdapters` defaults to `["simulator"]` (`Server\Program.cs:242`). | Confusing for production users. A simulator connection can be created on a live site. | Hide the simulator adapter unless `Development` or an explicit `Simulator:Enabled` setting is on. | S |
| GAP-29 | Low | Telemetry depth | No Npgsql spans, runtime or process metrics, or Python worker telemetry (`telemetry.md` "Not yet covered"). | Slow-query and memory issues are hard to diagnose. | Add `Npgsql.OpenTelemetry` and runtime instrumentation packages. | S |
| GAP-30 | Low | Localization | English only. Keys exist. | Non-English sites blocked. | Add one pseudo-locale to CI to prove completeness. Add real locales on demand. | S |

---

## 5. Stale or contradictory documentation

| # | Document | Problem | Evidence in code |
| --- | --- | --- | --- |
| D1 | `README.md` (root) | "Current status: Architecture and requirements baseline are being established before feature implementation." | The product is largely built. |
| D2 | `docs\development\roadmap.md` | Lists SignalR browser client (gap 5), OpenTelemetry (gap 6), audit read API (gap 9), module packages (gap 1) and real providers (gap 3) as missing. Status "proposed 2026-10-18". | `ChangesHub.cs` and `signalrConnection.ts`; `WellSiteAutoPilot.Telemetry`; `/security/audit-events`; `/logic-modules/packages`; ForeSite and CygNet adapters. |
| D3 | `docs\adr\ADR-008-live-update-signal.md` | Status *Proposed*; "hub waits for #92". | The hub and client are implemented and used. |
| D4 | `docs\design\provider-command-seam.md`, `control-command-framework.md` | "No code accompanies this document." | `GatewayControlCommandSink.cs`, `ConnectionCommandCatalog*.cs`, `AdapterCommands.cs`, `/connections/{id}/command-catalog`. |
| D5 | `docs\design\connections-workflow-design.md` | "Nothing here is implemented." | Connections, discovery, import, source-checks and the monitor are implemented. |
| D6 | `docs\design\user-access-directory-ux-plan.md` | "No UI, API … has been implemented." | `/security/directory/groups`, `DirectoryGroupPicker.tsx`. |
| D7 | `docs\development\petrovisor-adapter-poc.md` | "research / design only; … no runtime changes." | `Integration.PetroVisor` is registered in `AdapterCatalog`. |
| D8 | `docs\implementation\cygnet-adapter.md` | Says capabilities are `AssetDiscovery` and `CurrentData` only. Says "There is no simulated CygNet". | History, alarms and point catalog are declared (`CygNetAdapter.cs:80`, `CygNetActiveAlarms.cs`, `CygNetPointCatalog.cs`). `SimulatedCygNetClient` is selected by `CygNet:Simulator:BaseUrl` (`IntegrationGateway\Program.cs`). |
| D9 | `docs\implementation\control-operator-runbook.md` | "Only the simulator sink exists". | A `Provider` sink kind exists, routed via the Gateway (still simulator-only at the Gateway). The wording should distinguish sink kind from adapter. |
| D10 | `docs\architecture\architecture-baseline.md` | Gateway = "CygNet adapter, WAMI adapter". | ForeSite and PetroVisor are absent from the baseline. WAMI is absent from code. The Python worker host is listed as a production process but is a stub. |
| D11 | `cygnet-wami-integration-research.md` and roadmap step 8 | Target CygNet 9.7+ via the **Bridge API**. | The implementation uses the installed COM/managed API in-process. No ADR records this. |
| D12 | `installer\README.md` | "The installer pipeline will be introduced with the first runnable application skeleton." | The pipeline exists, and CI installs twice. |
| D13 | `poc-gap-register.md`, `poc-master-plan.md` | Branch-centric. They state the merged `feature/poc-integration` "has NOT been built or tested as a whole". `develop` head quoted as `d78865d`. Many items marked "Done, pushed" refer to branches, not `develop`. | Not clear which items are on `develop`. For example, the WAMI client and authoring isolation are not on `develop`. |
| D14 | 16 broken references | Point to docs missing on `develop`, for example `docs/design/wami-provider-and-multi-provider-logic.md`, `scheduler-load-probe.md`, `schedule-management-probe.md`, `cygnet-relative-facilities.md`, `adapter-experience.md`, `authoring-local-poc.md`, `console-web-authoring-plan.md`, `docs/implementation/local-poc-runbook.md`, `poc-handoff-index.md`, `provider-logic-module-gaps.md` (including a malformed doubled path in `foresite-native-applicability.md`), `docs/architecture/connections-and-asset-discovery.md`, `docs/development/connections-implementation-plan.md`, `docs/poc/connections-205-findings.md`, `foresite-first-module-authoring-plan.md`. | Run a link check in CI. |
| D15 | `ADR-006` | Status "Proposed for implementation … no runtime behaviour changes until a verified cutover". | The grant-based model is the running system (`ScopedGrantEvaluatorTests`, `/security/users/{id}/grants`). Mark it Accepted or Implemented. |
| D16 | `ADR-011` vs execution modes | "Logic Modules in this release only advise." | Autonomous mode is implemented and governed (against the simulator). Reword: "CygNet integration only advises". |
| D17 | `modules\authoring\README.md` | "Approved .NET packages can run through the production V3 Shadow host." | `poc-master-plan` C2/C3 says V3 provider roles are "prototyped in tests; install/run not wired". Clarify which manifest V3 is meant. |

---

## 6. Quick wins (S effort, high value, low risk)

1. **Real health checks** (GAP-08). Register Npgsql, NATS/JetStream, Object Store and outbox-age checks on the Server, and the CygNet runtime check on the Gateway. Make `PlatformInformationService` stop hard-coding the Server as Healthy.
2. **Bound JetStream streams** (part of GAP-07). Add `MaxAge`/`MaxBytes` and discard-old on `WSA_EXECUTION`, `WSA_CONTROL` and `WSA_INTEGRATION` in `JetStreamTopology.cs`, configurable from settings.
3. **Gate on readiness, minimal version** (GAP-02 first slice). Add a `GATE_DEPENDENCY_UNAVAILABLE` refusal when the DB/NATS health checks are not Healthy, before the full ADR-009 model.
4. **Hide the simulator adapter in production** (GAP-28). Change the `AllowedAdapters` default to empty for installed builds.
5. **Revoke UPDATE/DELETE on `audit.audit_events`** for the runtime database role (part of GAP-10). Add a migration and a grant script in the bootstrapper.
6. **Add product meters** for gate refusals by code, outbox age, schedule lag and provider call outcomes (part of GAP-09). Use the existing `WellSiteAutoPilot.*` meter wildcard.
7. **Documentation sweep** (D1–D17). Update README status, the roadmap "what exists" table, ADR-006/008 statuses, and the "no code" banners. Fix or remove the 16 dead links. Add a markdown link check to CI.
8. **Stop shipping the Python worker files**, or label them "not yet a service" (GAP-11), so operators are not confused.
9. **Pre-upgrade backup prompt.** The bootstrapper runs `pg_dump` when it is on PATH and prints the location. Document the manual restore. This is the first slice of GAP-05.
10. **Add Npgsql and runtime OTel instrumentation** (GAP-29). These are package additions only.

## 7. Strategic improvements (M/L effort, need owner decisions)

1. **Real-world control path**: GAP-01 + GAP-03 + GAP-14.
   - Approve the command-seam decisions.
   - Add control ownership and manual-override detection.
   - Build the dry-run provider sink on live sites.
   - Then add ForeSite set-point writes with readback and change windows, behind per-connection opt-in and the licence check.
   - Supersede ADR-011 only for an explicit CygNet command allow-list.
2. **One readiness and maintenance model** (GAP-02, GAP-04). Implement ADR-009 end to end: per-capability readiness, audited maintenance mode, bootstrapper drain-before-upgrade, and a UI banner.
3. **Operations package for V1**: GAP-05, GAP-06, GAP-07, GAP-09, GAP-25.
   - Write a retention policy with a purge service.
   - Provide a backup and restore runbook and test.
   - Record an HA/DR ADR with RPO/RTO.
   - Ship an alert pack and an Operations Guide.
   - Make these exit criteria for the first customer pilot (master plan H8).
4. **Compliance-grade audit** (GAP-10): immutable audit, hash chain, export, asset-scoped readers, and a per-asset set-point history timeline (master plan rec. 10).
5. **Runtime breadth**: GAP-11 Python worker, GAP-12 WAMI calculation adapter and manifest V3 roles, and GAP-13 package signing with process isolation. Decide V1 scope explicitly. If any is deferred, amend the locked requirements so the docs stop promising them.
6. **Adapter platform**: GAP-18–21.
   - Finish the CygNet v2 adapter phase: per-adapter rule registration, own vocabulary, catalog quantity model, and COM isolation early because of Gateway blast radius.
   - Promote PetroVisor beyond inventory.
   - Add a canonical UOM and data-quality layer.
   - Add a shared adapter conformance suite (master plan rec. 12).
7. **Commercial and deployment model**: GAP-14 licensing, GAP-15 multi-site/Runtime Node topology, GAP-16 single-tenant decision, GAP-17 secret vault and per-connection identity.
8. **Evidence-based autonomy**: GAP-22 promotion scorecard, run replay and explainability (master plan recs. 2–3), and recommendation de-duplication and supersede. Together these turn Shadow history into the justification for enabling Autonomous.
9. **Requirements traceability** (GAP-27). Expand the baseline index into numbered requirements and link ADRs, tests and this gap register to them. Make future reviews mechanical.

---

### Appendix: method and limits

- Inventory of `src\` (21 projects), `tests\` (28 projects), `docs\` (≈110 markdown files), the installer and the bootstrapper.
- Targeted greps for licensing, maintenance, retention, backup, tenancy, health checks, meters, signatures, ownership, UOM, WAMI and Python.
- Route inventory of `Server\Program.cs` and `IntegrationGateway\Program.cs`.
- Automated dead-link scan over `docs\**\*.md`.
- CygNet v2 docs 00, 18, 21 and 22 read in full. Others were skimmed by title.
- Limits: no build, test run or live provider check was performed. Branch-only work (`feature/poc-*`) was not inspected, so items there are reported as missing on `develop`.
