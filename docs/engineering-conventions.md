# Engineering conventions

This document records the initial, deliberately small set of conventions for WellSite AutoPilot. Prefer repository-native .NET and frontend tooling; do not introduce a custom framework to enforce style.

## MVP development policy (2026-10-16)

The product is in phase-one development; no release branch has been cut.
Prefer the smallest complete implementation that satisfies the agreed design.

- Development databases are disposable. When an intentional schema change
  requires a reset, document the reset and update the development seeds and
  installer/migrator path together. Do not build data-preservation, backfill,
  or reversible migration workflows for unreleased development snapshots.
  Never reset a database automatically or assume an arbitrary database is
  disposable; resets are explicit development operations.
- Remove obsolete code, tables, endpoints and UI when their replacement is
  complete. Avoid parallel legacy/new runtime implementations and speculative
  feature flags, rollout state machines or compatibility adapters.
- Keep authentication, paired permission/Asset authorization, last-admin
  protection, atomic writes, durable messaging and useful audits. MVP scope
  reduces rollout machinery; security and data-integrity invariants remain.
- Clean up code touched by a feature when it reduces duplication or makes a
  boundary easier to understand. Defer repository-wide formatting, generic
  frameworks and file splitting based only on line counts. Extract cohesive
  API registrations or page components when the current change needs them.
- Before cutting a release branch, establish the supported schema/API/message
  baseline and customer upgrade, compatibility and recovery requirements.
  After that baseline, preserve supported customer data and contracts.

### Current cleanup priorities

1. Complete scoped authorization, then remove legacy role/scope
   authority and migration-only administration screens/endpoints together.
   Until that replacement is validated, legacy remains the current authority;
   do not remove only half of an enforcement path.
2. Reuse the existing paired-grant SQL predicate and pure evaluator. Collection
   filtering must precede pagination for Assets, Configured Logic, Executions
   and Recommendations; grant revocation and mutations need one consistent
   database concurrency boundary.
3. Split `Server/Program.cs` route registration and `src/web/src/App.tsx`
   composition along actual feature boundaries as those areas change. Their
   size warrants attention, not an unrelated rewrite ahead of enforcement.

## Backend (.NET 10)

- Follow the root `.editorconfig`. Use `dotnet format WellSiteAutoPilot.slnx --verify-no-changes --no-restore` to inspect formatting drift; apply `dotnet format WellSiteAutoPilot.slnx` to fix it locally.
- Use asynchronous APIs for I/O (database, network, messaging, filesystem); name them with the `Async` suffix. Keep pure mapping, validation, and calculations synchronous.
- Accept and propagate `CancellationToken` for cancellable I/O and background processing. Avoid blocking on tasks with `.Result` or `.Wait()`.
- Prefer dependency injection, structured logging with stable event identifiers, and domain-specific error codes over ad hoc service locators and unstructured exception strings.
- Keep authentication and authorization enforcement server-side; UI permissions are hints, never security boundaries. Control actions require explicit policy validation and auditable identity.
- Add tests for concurrent requests, duplicate delivery, cancellation, and failure recovery where behavior crosses persistence or messaging boundaries.

## Frontend (React / TypeScript)

- Use ESLint, TypeScript checks, and Prettier when the actual frontend workspace is established. Keep lint and format checks separate from application builds.
- Prefer small, accessible, reusable components. Extract thin grid/chart wrappers when concrete screens share behavior; do not create a generic UI framework in advance.
- Make UI strings localization-ready; render times and units using explicit locale/timezone context.
- Preserve responsive layouts and keyboard-accessible controls for industrial panels and desktop use.

### File names (web app)

Name a file by what kind of file it is.

| Where | Kind | Style | Example |
| --- | --- | --- | --- |
| `src/web/src` | `.tsx`: React components, named after the main component | PascalCase | `AuthoringFlow.tsx` |
| `src/web/src` | `.ts`: helpers, models, hooks (hooks start with `use`) | camelCase | `navigationGuard.ts`, `useRuleDiagnostics.ts` |
| `src/web/src` | `.css`: named after the component or area it styles | camelCase | `dataTable.css` |
| `src/web/tests`, `src/web/scripts` | every file, named after the behaviour it checks or the job it does | kebab-case | `authoring-unsaved-guard.test.tsx` |
| `src/web/src`, `src/web/tests`, `src/web/scripts` | folders | kebab-case | `interaction` |

- A one-word name is all lowercase in every style (`localization.ts`, `setup.ts`).
- Name a test after the behaviour it checks, not after the camelCase module it imports:
  `authoring-saved-copy.test.tsx`, not `authoringSavedCopy.test.tsx`. A test usually covers more than one module.
- The generated API client (`src/web/src/api/generated`) keeps its generator's names.
- Exceptions are listed, with their reason, in the file-name check: `main.tsx` (the Vite entry point) and
  `components/common.tsx` (several small shared components). Add one only with a reason.
- Across the whole repository, no two tracked paths may differ only by letter case. Windows and macOS treat them as
  one file, which once broke a Windows checkout.

## Project boundaries

- Do not bypass backend authorization with UI-only checks.
- Do not allow Logic Modules to call CygNet, WAMI, PostgreSQL, or NATS directly.
- Do not allow Logic Workers to execute physical control commands directly.
- Do not run production EF migrations automatically during normal application startup.
- Do not store credentials, certificates, customer data, or production endpoints in the source tree.
- Keep provider-specific code behind integration contracts.
- Preserve correlation IDs across APIs, messaging, workers, and integrations.
- Production project references keep their layers apart. Domain, contracts and application layers do not
  reference persistence, server, gateway, worker, or simulator implementations; the .NET worker does not
  reference persistence or the integration gateway implementation.
- The TypeScript API client and transport DTOs are generated and never edited by hand; the generator is the
  source of truth (`src/web/src/api/generated/README.md` explains it).
- Reuse existing repository queries, validation, saved-view storage, transport and message lifecycle helpers
  before adding new ones. Keep scoped and unrestricted APIs distinct, and factor identical mechanics privately
  only when their behavior is truly the same.
- When modifying a scoped query, SQL scope filtering precedes `Take`, and scoped/unscoped parity is covered
  in tests. Add parity tests whenever a filter, ordering rule, scope check, or paging behavior changes. Never
  replace an explicit security boundary with a nullable authorization sentinel.
