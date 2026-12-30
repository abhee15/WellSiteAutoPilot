# Generated adapter stubs

One file per installed adapter that modules can be written for (ForeSite, CygNet
and the provider simulator today). Each is the `adapter.json` a module project
carries: the adapter's key, description version, name and external sources, and
its asset types. Each asset type has its resource kind, the words for it, how the
provider classifies such objects (ForeSite's well type, or `null`) and what can be
read from it: current, history, well-test, daily and alarm quantities, asset
attributes (facts it records about the asset, read as text, such as a
controller's device type), structured reads, its reading families, whether it serves daily values, setpoints and alarm
counts at all, and the classes a reading exists for when it does not exist for
every class.

A reading family (`quantityNames`) is how an adapter serves readings by name
instead of from a fixed list: any quantity whose whole name matches `pattern` is
read with `capability`. CygNet reads any point a facility names (current and
history), and ForeSite any field of its daily record and the count of one alarm
type. A pattern is a regular expression in the subset .NET, JavaScript and Python
share, matched against the whole name (Python's `re.fullmatch`).

A module input is served when any asset type of the adapter serves it; which asset
type a role reads from is settled per asset when the module is configured.

The files are generated from the installed adapter descriptors
(`AdapterReadRule.ForAssetTypes`), never edited by hand. CygNet is described as
on a Gateway with the CygNet API installed. A test fails when a descriptor's reads
change and these files were not regenerated. To regenerate them, the copy and
the adapter version named in `tests/fixtures/module-project`, and the description version
record, from the repository root:

```sh
WSA_WRITE_ADAPTER_STUBS=1 dotnet run --project tests/WellSiteAutoPilot.ConnectionImportTests
```

To start a project offline, copy the stub for your adapter into the project
folder as `adapter.json`. A project downloaded from the app already has it.
`module project validate` then checks each input against what the adapter can
read (see [../schemas/README.md](../schemas/README.md#module-projects)). A new
adapter gets a stub here by being installed and declaring its reads; nothing in
this folder names an adapter by hand.

## Description versions

A stub, and a downloaded project, name the description version of the adapter
they were written against. The tests keep a fingerprint of each version of each
adapter's authoring surface (asset types, classifications, reads, the classes
each read applies to, read groups, external sources) in
`tests/fixtures/adapter-description-versions.json`, and fails when the surface
changes and `AdapterDescriptor.DescriptionVersion` was not raised. Raise it, then
regenerate as above: the record gains the new version and never rewrites an old
one. Rewording a read's name or documentation needs no new version.
