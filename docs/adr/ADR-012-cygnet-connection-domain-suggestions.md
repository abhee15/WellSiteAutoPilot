# ADR-012: A CygNet connection names a domain, and the host offers the domains it knows

## Status

Accepted.

## Context

A CygNet connection reaches one domain (ADR-011). People entered the domain number by hand, although the CygNet client on the Gateway
host already records which domains it can reach (the list CygConn shows). Typing a wrong number fails only later, on a slow test.
The adapter that talks to CygNet (`cygnet-com` today, a Gateway or Bridge adapter later) is a separate adapter and a separate
connection; the provider is CygNet in every case.

## Decision

- A connection stays one domain, with an optional `SITE.SERVICE` scope. An empty scope reads every facility service in the domain.
- An adapter setting may declare `HasSuggestions`. The Gateway then answers
  `GET /adapters/{adapterKey}/settings/{fieldKey}/suggestions` with values and the words to show, and the Server relays it at
  `GET /connections/adapters/{adapterKey}/settings/{fieldKey}/suggestions` for people who manage connections. This is provider
  neutral: the Server and the web UI know nothing about CygNet.
- For CygNet the domain setting offers the domains in the host's CygNet client configuration (machine level and readable user
  profiles) that have an ARS address on record. The answer carries the domain number and whether the server or only a user profile
  knows it. The ARS address is never returned.
- The list is a convenience. The person can still type any domain, and the connection test remains the proof.
- Reading that configuration is read-only. Nothing is written or registered on the host.

## Consequences

- A host with no CygNet client, or an account that cannot read the profiles, offers no suggestions and the field behaves as before.
- A Gateway running as a service account may not see a user's profile; domains known only there are not offered. The domain can
  still be typed.
- Another adapter can offer suggestions for its own settings without a Server or web change.
