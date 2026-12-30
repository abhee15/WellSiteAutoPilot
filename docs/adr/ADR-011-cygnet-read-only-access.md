# ADR-011: CygNet access is read-only and provider-neutral

## Status

Accepted.

## Context

CygNet is a platform of services (PNT, FAC, DDS, CAS, VHS, UIS and others), not a single application. The Gateway reaches it through
the CygNet API already installed on the Gateway host, loaded at run time with dynamic calls (ADR-005). About a hundred members on those
clients write: Poll and Send commands, point and facility edits, alarm acknowledgement. An interface cannot stop a dynamic call, and
Logic Modules in this release only advise.

Probes also showed that Windows Integrated authentication reaches CygNet with the same results for a user and for the Gateway service
account, that one connection reaches exactly one CygNet domain, and that no CygNet component may be registered by Well Site AutoPilot.

## Decision

- Every provider member the CygNet integration invokes must be on an explicit read-only allow-list. The allow-list lives in
  `ReadOnlyInvocationChecks`, and its test fails when a call outside it appears, when an allow-listed read is no longer used, or when
  reflection that could reach another member is introduced.
- Adding a provider call means adding it to the allow-list in the same change, so a reviewer sees every new provider member.
- Commands (Poll, Send, set-point writes) are out of this release and stay off the allow-list.
- The integration remains optional: nothing is registered or shipped for CygNet, and a host without CygNet reports that it is not
  installed. A future REST gateway is another provider behind the same adapter, not a change to the module contract.
- One connection is one CygNet domain. Several domains are several connections.

## Consequences

- A new read needs a one-line, reviewed allow-list change, and a write cannot be added by accident.
- The scan is textual, so it guards names rather than types; reviewers still judge each new call.
- Enabling commands later needs its own decision, authorisation model and audit trail.
