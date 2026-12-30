# ADR-014: A refused read carries the provider's own message beside its code

## Status

Accepted.

## Context

Failures cross process boundaries as stable codes, and upstream text stays behind the Gateway (error-handling, authorized
connection reads). That kept settings, credentials and HTML login pages away from the browser and the worker, but it also dropped
the one thing an author needs when a provider refuses a read: what the provider said. Live, every setpoint input failed with
`FORESITE_SETPOINTS_ERROR` while ForeSite was answering "Failed to execute UIS command GETSPDATA on well 10 (…)", which means the
controller link is down. The app showed only "Foresite setpoints error", and the other inputs' "too old" made a down controller
look like a stale feed (gaps 28 and 42). ForeSite's reader already captured the text, but the Gateway discarded it.

## Decision

- A failure may carry a **provider message**: the status text a provider returns in a field it means for people (ForeSite's
  `ErrorMessage`). An adapter opts in per field, by setting it explicitly. It is never upstream body text, an HTTP error page, an
  exception message, a diagnostic explanation or connection settings, all of which stay excluded as before.
- The code stays the contract. The UI decides from codes and structured fields, never from the message; the message is shown as
  text beside the code.
- `ProviderMessages.Normalize` (Failures) defines the form: control and invisible formatting characters (bidirectional overrides,
  zero-width characters) removed, whitespace folded to one space, at most 500 characters, and an ellipsis when shortened. Every
  boundary normalizes on receipt: `WellSiteAutoPilotException.ProviderMessage` on creation, the Server reading the Gateway's
  problem, the worker reading the broker reply, and persistence, which drops (never the row) any message that is not normalized.
- It travels as optional, additive fields: `providerMessage` on problem details, on `ExecutionReadReplyV1` and on
  `ExecutionInputDiagnosticV1`; `failureInputId`/`failureProviderMessage` on the live preview and `providerMessage` on the asset
  compatibility check. Older senders omit them and older readers ignore them.
- It is provider neutral. Any adapter, built in or registered, sets `ProviderMessage` on the failure it throws; nothing above the
  Gateway knows a provider. The automated tests prove it with the made-up test bench adapter as well as ForeSite.
- A failed run keeps at most 4,096 characters of provider messages across its input evidence, so the provider's words never push
  the stored evidence past its 32 KiB cap; past that a row keeps its code and loses only the message.

## Consequences

- Live preview names the input that stopped it and shows what its provider said; the asset check shows it per input; run details
  show it on the input and beside the run's failure. A down controller reads as such.
- Provider text now reaches people who can already read that asset through the app. It can name provider internals such as a
  controller service; that is what an author needs to act, and they see the same text in the provider's own screens.
- An adapter that wants its words shown must set the field deliberately; a new read path shows nothing by default.
- ForeSite's setpoint reads, saved setpoint groups and trend reads report their `ErrorMessage` today. The reason a ForeSite unit
  refuses setpoint reads (gap 14) is still for the ForeSite team; this decision only makes the refusal visible.
