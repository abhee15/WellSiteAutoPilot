# Module review change-request workflow

Status: implemented · 2026-12-15 · author withdrawal added 2026-12-17 (P234)

## Problem and current behavior

Module Authoring stores each submitted package and its evidence under the exact
draft revision, but it does not store a review outcome. The pending queue is
currently inferred from “submission exists and its package is not approved.”
That leaves four related gaps:

- a reviewer cannot return work to its author with actionable feedback;
- the author API cannot tell an author which revision is in review (the web UI
  currently tries the reviewer-only pending queue instead);
- a submitted draft can still be edited while its earlier revision remains in
  the queue, allowing multiple apparently pending revisions for one draft; and
- approval and a future change request would race unless both decisions share a
  persistence concurrency boundary.

The submitted package bytes and evidence are already immutable and remain the
review record. They must not be overwritten or deleted when changes are asked
for.

## External pattern reviewed

Common code review tools treat “request changes” as a blocking review outcome. The
author updates the work and explicitly requests review again; the earlier review
remains in history. Azure DevOps exposes the equivalent reviewer state as “wait
for author.” The useful product pattern is therefore a review cycle, not a
mutable draft toggled between two labels.

## Lifecycle

For each submitted draft revision, the review state is derived from two existing
authorities plus one new decision:

| State | Durable authority | Editable by author |
| --- | --- | --- |
| In progress | no pending submission for the current draft | yes |
| In review | submission decision is `Pending` and its exact package is not approved | no |
| Changes requested | submission decision is `ChangesRequested` and its exact package is not approved | yes |
| Withdrawn | submission decision is `Withdrawn`: the author took it back before any decision | yes |
| Approved | the exact package is customer-approved in the module catalog | no; create a new module version |

The author-facing module stage returns to **In progress** after a change request
or a withdrawal. A submission's own closing decision wins over package approval
when its status is derived, so an identical package approved later through a new
revision does not relabel the closed one.
The review metadata remains visible as context, including revision, reviewer,
time, and required feedback.

The normal transition is:

1. Save draft revision N.
2. Submit revision N; its immutable package is `Pending`.
3. A reviewer either approves that exact package or requests changes with a
   required reason.
4. After a change request, the author edits and saves. The draft becomes revision
   N+1 while the revision N submission and decision remain unchanged.
5. The author submits N+1 for a new review cycle.

Resubmitting revision N without a saved change remains invalid. Only one pending
submission may exist for a draft.

### Author withdrawal

While revision N is `Pending`, its author can withdraw it:

1. The owner confirms **Withdraw from review**; the server records `Withdrawn`
   on the revision N submission with no reason, and audits
   `guided-submission.withdrawn`.
2. The submission leaves the review queue, reviewers see it as withdrawn, and
   the draft is editable again.
3. Revision N stays closed history. Submitting again always uses a new revision:
   after a change the author saves N+1 as usual; to send the same content back,
   **Submit** first saves it unchanged as N+1 and then submits N+1.

Withdrawal is not available once the revision is approved, returned for changes,
or already withdrawn, and it cannot reopen a closed revision. Blocking edits
during review (rather than withdrawing automatically on edit) keeps the
reviewer's snapshot stable and makes taking work back an explicit, audited act.

## Authorization and audit

- Reading and requesting changes use the deployment-wide
  `logic.authoring.review` permission. It already governs the review queue and
  submitted-revision detail. Its UI description changes from read-only wording
  to review wording.
- Approval continues to require `logic.manage`; a change request does not grant
  package trust or runtime authority.
- The author continues to require `logic.authoring.manage` and ownership to edit,
  resubmit, or withdraw. Another author's draft reads as not found, and review
  or catalog authority alone cannot withdraw someone else's submission.
- A change request requires bounded, non-control plain text and records reviewer
  identity, timestamp, reason, correlation ID, draft ID, and submitted revision
  in the audit trail.

## Persistence and concurrency

Add review-decision metadata to the immutable submission row. `Pending` is the
default; `ChangesRequested` and `Withdrawn` are the stored outcomes that close a
revision without approval (a database check constraint allows only these three). Approval stays
authoritative in the module catalog so it cannot drift from package trust.

Request-changes and withdraw share one serializable decision path that:

1. rechecks `logic.authoring.review` authority (request-changes) or
   `logic.authoring.manage` plus draft ownership, with the draft row locked
   (withdraw);
2. locks/conditionally updates only a `Pending` submission;
3. verifies that the exact package is not already approved; and
4. writes the decision and audit event atomically.

The module-approval transaction must read the guided submission decision before
approving a matching package. Conversely, request-changes reads the package's
catalog state before changing the submission. Their serializable read/write
dependency makes concurrent approve/request-changes and approve/withdraw attempts
choose one result; the loser receives a structured conflict
(`GUIDED_SUBMISSION_NOT_PENDING` or `GUIDED_SUBMISSION_REVIEW_CONFLICT`) and
reloads. Approval also refuses a package whose guided submissions are all
returned or withdrawn, including through the general module approval endpoint;
the same bytes submitted again as a new pending revision can be approved.

Draft edit and submit transactions reject any pending submission for that draft.
This creates one server-enforced lifecycle regardless of client behavior.

## API and UI shape

- Owner draft responses include their latest submission summary and derived
  review status. Authors no longer need reviewer permission merely to see their
  own module stage.
- Submission detail includes its derived status and any change-request metadata.
- Add `POST .../submissions/{revision}/request-changes` with a required reason.
- Add `POST .../submissions/{revision}/withdraw` with no body, for the owner.
- The review page presents **Approve** and **Request changes** as distinct
  actions when the caller has the corresponding permission.
- After requesting changes, remove the item from the pending queue and show a
  clear success result.
- The authoring editor is read-only while `In review`, then shows the reviewer’s
  feedback and enables editing when changes are requested.
- While `In review` the author sees **Withdraw from review**, confirmed in a
  panel. A refused withdrawal reloads the draft so a decision taken meanwhile
  shows. A reviewer whose decision is refused sees the review reloaded the same
  way, so a withdrawal by the author replaces stale actions.
- Keep the workspace order `Modules`, `Reviews`, `Starter kits`, with Starter
  kits last as previously agreed.

## Verification gates

- Domain validation: blank, control-character, and over-limit feedback.
- PostgreSQL lifecycle: request changes, edit to N+1, resubmit, retained revision
  N evidence, owner status without reviewer permission, and only one pending
  revision.
- PostgreSQL concurrency: approve versus request changes; edit/submit versus a
  pending review; revoked reviewer authority at write time.
- Withdrawal (PostgreSQL and HTTP): owner only, refused after any decision,
  removed from the queue, audited once, same revision not resubmittable,
  identical resubmission approvable, approve versus withdraw has one winner.
- HTTP/API: permission boundaries, validation errors, conflict responses, and
  generated-client consistency.
- Web interaction: reviewer decision, author locked/unlocked states, feedback,
  resubmission, refresh/deep-link behavior, tab order, keyboard and accessible
  labels.
- Full solution build, frontend checks, PostgreSQL suite, generated API check,
  installer validation, and desktop/tablet/mobile review screenshots before the
  change is ready.

## Deliberately deferred

- Threaded or line-level review conversations.
- Reviewer assignment and notifications.
- Editing a reviewer’s submitted snapshot or letting a reviewer edit the
  author’s draft.
