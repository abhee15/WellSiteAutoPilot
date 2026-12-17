# Generated adapter stubs

One file per installed adapter that modules can be written for (ForeSite, CygNet
and the provider simulator today). Each is the `adapter.json` a module project
carries: the adapter's key, description version, name and external sources, and
what it can read (the resource kind, current, history and well-test quantities,
structured reads, and whether it serves daily values, setpoints, alarm counts and
named points).

The files are generated from the installed adapter descriptors
(`AdapterReadRule.FromDescriptor`), never edited by hand. CygNet is described as
on a Gateway with the CygNet API installed. CI fails when a descriptor's reads
change and these files were not regenerated. To regenerate them, and the copy in
`tests/fixtures/module-project`, from the repository root:

```sh
WSA_WRITE_ADAPTER_STUBS=1 dotnet run --project tests/WellSiteAutoPilot.ConnectionImportTests
```

To start a project offline, copy the stub for your adapter into the project
folder as `adapter.json`. A project downloaded from the app already has it.
`module project validate` then checks each input against what the adapter can
read (see [../schemas/README.md](../schemas/README.md#module-projects)). A new
adapter gets a stub here by being installed and declaring its reads; nothing in
this folder names an adapter by hand.
