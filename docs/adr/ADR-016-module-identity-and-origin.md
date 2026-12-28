# ADR-016: A module's id is opaque identity, its name is free, and its origin is recorded apart

## Status

Accepted by the owner on 2026-12-28 ("Build both", for gaps 63 and 11). Gap 63 is built by PR 958 (sample starts and the
origin); gap 11 by the change that follows it (Copy as new module).

## Context

Gap 63 (CygNet adapter round, 2026-12-28): a draft started from a sample took the sample's module id plus six random characters,
for example `lm.cygnet-rod-load-check-0e33ba`, while its display name was the author's ("CygNet daily rod load range"). The id
could never change, so a module read as the sample it came from. A module started blank already had an opaque id
(`authoring.` and a random UUID), so the two ways in disagreed about what an id is.

Gap 11 (P231): "Create new version" keeps the module id, as it must for a fix, but the author can rename it there, so a rename
looks like a new module while the Modules page, which groups by id, still shows one module. There is no action that copies an
approved module into a new, separate one.

Other platforms settle this the same way:

- Microsoft Business Central: an app's `id` (a GUID) is its identity and must not change once published; its `name` and
  `publisher` are not part of the identity and may change with a new version; an app copied from another must get a new `id`.
- MSIX: package identity is for the system and stays stable; the display name is for people and may change with branding.
- NuGet: a package id cannot be renamed; a "rename" is a new package, with the old one pointing to it.
- Grafana: a copied dashboard gets a new UID, and titles may repeat. GitHub: a repository made from a template is a new,
  independent repository.

## Decision

- **A module id is identity for software, never a name for people.** It is opaque (`authoring.` and a random UUID, the form a
  blank module already has), assigned once when a new module is made in the app (`GuidedModuleIds.New`) and never derived from a
  name, a sample or another module. Nothing changes it later.
- **The display name is free.** The author can change it on any draft, a new version included; renaming does not make another
  module.
- **Where a module came from is recorded apart from its identity.** A draft holds an `origin` (kind, source id and title), set only
  by the server when it makes the draft and kept through every edit and new version; a client cannot set or change it. A sample
  start records the sample (kind `Sample`). The draft and its review show it ("Started from the sample …").
- **Two actions, two meanings (gap 11).** "Create new version" stays the way to change the same module (same id, next version).
  "Copy as new module" (`POST /guided-module-drafts/{id}/copy`, offered beside it on an approved version) makes a new module: a
  new opaque id, version 1.0.0, a name that does not collide with the author's drafts, and the copied module, name and version as
  its origin (kind `Module`). Renaming a new version is allowed, since it is still that module, and the name field says so and
  points to the copy. A code draft is copied offline, since its identity is written in its project.
- **Existing modules keep their ids.** Changing an approved module's id would cut it off from its versions and configurations, so
  modules already started from a sample keep the id they have; only new starts follow this decision.
- A code project imported from offline keeps the module id written in its manifest: the project, not the app, made that module.

## Consequences

- A sample start no longer reads as the sample, and two different modules never share a sample's name in their ids.
- Provenance survives the module's whole life without tying it to its source: changing or removing a sample changes nothing about
  modules started from it.
- Ids stay unreadable on purpose; wherever an id is shown, it is technical detail beside the name.
