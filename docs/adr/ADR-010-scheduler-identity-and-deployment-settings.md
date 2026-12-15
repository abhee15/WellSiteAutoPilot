# ADR-010: Scheduler identity and deployment settings

## Status

**Accepted by owner direction (2026-11-16):** choose the best long-term solution, then implement without waiting
for approvals. Implementation lands in slices (see Rollout).

**Amended (P235):** a fresh install has no Scheduler user until an admin completes the Rollout step 5 installer
slice, which is still open. Until then, every scheduled live read fails closed, even though the Integration
Gateway's account already makes the calls to ForeSite and CygNet under its own identity (see Context).
`Scheduler:ReadAuthority:Mode` now selects between two behaviors: **Gateway** (default) runs the scheduled read
under the Gateway's own account and skips only the per-user grant check described below; **ServicePrincipal**
(opt-in) is the original option-1 behavior, unchanged. See "Read-authority modes (P235)" below for the detail;
the rest of this ADR describes the ServicePrincipal path and still applies to it unchanged.

## Context

Scheduled runs have no signed-in person, but live provider reads are authorized against an identity. Today that
identity is the setting `Scheduler:ReadAuthority:ServicePrincipalUserId`, resolved by
`ScheduledReadAuthorityProvider`, which re-checks on every occurrence that the user exists and is active (fail
closed) and audits every refusal and use. Nothing in the installer sets it, so installed Windows deployments
refuse scheduled live reads with `EXECUTION_READ_AUTHORITY_REQUIRED`. The AppHost did not pass it to the Server
either (fixed for local development only in draft PR 592).

This is separate from provider access. The Integration Gateway calls ForeSite and CygNet under its own Windows
account (see `installer/README.md`, "The Integration Gateway's account"). That account is unaffected by this ADR.

Principles that apply: automation uses service identities kept separate from personal accounts; one all-access
service identity violates least privilege; scheduled, nobody-online work is the standard use for a service
identity; using a person's own user id is acceptable only for local testing because it breaks when that account is
disabled.

## Options

1. **One system Scheduler user**, created at install, read grants only. Simplest, works out of the box, broad.
2. **Per-schedule owner identity.** Least privilege and clear audit, but breaks when the owner is removed and is
   risky for Autonomous mode.
3. **Per-schedule or per-group service identity chosen by an administrator.** Most flexible, most to build.

## Decision

1. **Build option 1 for the MVP behind `IScheduledReadAuthorityProvider`**, so options 2 and 3 can be added
   without API or UI changes. The seam is the provider's inputs: it already receives the configured logic id,
   revision id and occurrence time, which is enough to select an identity per schedule later. The caller keeps
   treating the result as `DelegatedReadAuthority`.
2. **The Scheduler user is an ordinary `security.users` row** whose scoped grants bound what schedules may read.
   It has no ambient authority and no interactive sign-in. It receives read grants only; it never receives
   control, approval or `settings.manage` permissions.
3. **The installer creates or accepts the Scheduler user** and remembers the choice across upgrades, the same
   way it remembers the Gateway account. Silent install and bootstrapper options follow the Gateway's pattern.
4. **The setting is deployment-level and admin-editable**, stored in the database as an override of the
   configuration value, changed only through the Configuration page or its API, and audited in the same
   transaction as the change. Configuration file or environment values remain the fallback and the
   development path.
5. **Absence is surfaced, not hidden.** In ServicePrincipal mode, a missing, unset, inactive or deleted Scheduler
   user shows in the system readiness check (ADR-009) and as the "Not running" reason on affected schedules. Runs
   fail closed with the existing refusal codes; nothing falls back to another identity or another mode.
6. **Disabling or deleting the user revokes delegation on the next occurrence** (already the provider's
   behavior). No in-flight read continues under a revoked identity beyond its pinned read plan.

## Read-authority modes (P235)

A fresh install cannot run any scheduled live read until an admin creates the Scheduler user, grants it scope
and configures it (Rollout step 5 above). The Gateway account already makes the provider calls (see Context),
but it is a Windows account, not a `security.users` row, so the per-asset grant check in the decision above has
no user to evaluate against it. Requiring the ServicePrincipal setup before any schedule can run was correct for
the long-term, narrowly-scoped identity in option 1, but it is the wrong MVP default: it blocks every fresh
install from running a single scheduled read.

1. **Two modes, one provider seam.** `Scheduler:ReadAuthority:Mode` is `Gateway` (default) or `ServicePrincipal`
   (opt-in). `IScheduledReadAuthorityProvider`, the Scheduler user/principal code and the setting in the
   Deployment settings framework above are all kept, unchanged, for the opt-in path. Mode is resolved once, at
   request time, and pinned into the execution's persisted read authority; a later configuration change cannot
   alter an already-dispatched execution's behavior (no silent fallback between modes).
2. **Gateway mode skips only the principal's per-asset grant check.** Every structural pin check this ADR and
   `authorized-connection-reads.md` already require still runs unconditionally in both modes: the configured
   logic's active configuration, the Asset's owner and source binding, the connection enabled at the pinned
   revision, and the read plan's expiry/revocation. Gateway mode does not widen what a schedule can read beyond
   what is already pinned to it; it only removes the redundant check of a service-principal user that does not
   exist for this mode.
3. **An explicit audit actor is recorded in both modes** on `scheduler.delegation.used` and on refusals:
   `system:scheduler` in Gateway mode, `service-principal:{userId}` in ServicePrincipal mode. There is no
   anonymous or implicit actor.
4. **The active mode is visible, not silent.** It is shown on the Administration Scheduler read-authority page
   and reported in the system readiness check (ADR-009), alongside the existing principal status.
5. **Trade-off, accepted for the MVP default.** In Gateway mode a schedule can read any asset the Gateway can
   reach, regardless of who scoped it, because there is no per-user grant to narrow it further. That is
   acceptable for a single trusted customer deployment. Restricted or multi-team deployments, where per-user
   scoping of scheduled reads matters, should opt into ServicePrincipal mode and complete the Rollout step 5
   installer slice for it.

## Deployment settings framework (phase 1)

The Scheduler identity is the second deployment-level setting after the CygNet path, which justifies building
the Administration > Configuration page from the earlier settings design:

- Preferences are for people; Configuration is for the deployment.
- One typed registry declares each setting: key, type, validation, default, whether it is editable, and the
  permission that guards it.
- The database stores overrides only; the registry default and configuration sources supply everything else.
- `settings.read` and `settings.manage` permissions, enforced on the backend, never only in the UI.
- Every change is audited in the same transaction, with before and after values (no secrets).
- Difference from the earlier design: the CygNet path stays **read-only**; the Scheduler identity is
  **admin-editable and audited**.

## Consequences

- Installed deployments run scheduled live reads out of the box in Gateway mode, without waiting for the
  Scheduler user rollout step; ServicePrincipal mode remains available for restricted/multi-team deployments
  once that step is complete.
- One broad identity (Gateway, or ServicePrincipal under option 1) is a known trade-off, bounded by read-only
  grants, per-occurrence re-validation of every structural pin, and audit. Option 3 is the path to narrower
  identities.
- A new permission pair and a new typed registry become part of the security surface and need tests for scope
  and audit.
- The installer gains a remembered setting and a migration note for upgrades from builds without it; that
  remains required only for deployments that opt into ServicePrincipal mode.

## Rollout

1. Verify how an installed build receives the identity today (done: it does not; no installer path sets it).
2. Probe grants the identity needs and behavior when it is disabled or deleted.
3. This ADR and the design seam.
4. Settings framework phase 1: registry, storage, permissions, audit, Configuration page, Scheduler identity as
   first editable setting.
5. Installer slice: create or accept the Scheduler user, remember it across upgrades. Needed only for
   deployments that opt into ServicePrincipal mode (P235); Gateway mode needs no installer step.
6. Merge PR 592 after confirming the "Not running" reason appears.
7. Then overlap and catch-up policies.

## Open items

- Confirm retention for scheduled run history.
- Confirm Autonomous schedules skip stale runs through a bounded catch-up window.
- Confirm the Gateway account on the owner's machine in the Windows services list.
- Confirm the audit actor name `system:scheduler` is final, or should be made configurable per deployment
  (P235).
- Confirm whether the Administration Scheduler read-authority tab should remain visible (read-only, showing
  "not applicable in Gateway mode") or hide entirely when Mode is Gateway (P235).
