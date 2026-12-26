# Modules

Each folder is one capability: a module that an app or a shell can add on its own.

```
modules/<Name>/
  src/     the backend, one folder per project
  studio/  its Studio screens, where it has any
  tests/   tests of that backend
```

- A project's folders under `src/` and `tests/` are parts of its name, so the name says where it is.
- A folder is named after what its code does, not after the kind of types in it. A module has one folder per
  capability, and one per operation inside that ([ADR 0103](../docs/adr/README.md)).
- A module uses `foundation/`, `engine/`, and the `.Core` project of another module. `Elsa.Architecture.Boundaries.Tests`
  fails on anything else and lists the reviewed exceptions.

## Add a module

1. Create `modules/<Name>/src/<Project>` and add the project to `Elsa.Server.slnx`. Everything that lists projects by
   folder (the build, packaging, maps and test selection) finds it by its path.
2. Put a test project in `tests/` and add it to a tier in `tools/ci/test-tiers.json`.
3. Describe what others can replace or contribute in an `EXTENSION_POINTS.md` beside the project.

## Extension Builder

Most modules are features that a shell lists in `shells.json`. `Elsa.ExtensionBuilder.Api` is the exception: its build
worker and routes cannot live in a shell container, so a host calls `AddElsaExtensionBuilder(configuration)` and
`MapElsaExtensionBuilderApi()` itself. Its settings are under `Elsa:ExtensionBuilder`:

- `Enabled`: the Workbench adds it only when this is `true`.
- `TrustedRoles`: every route but `/capabilities` needs the caller to hold one; the management key's principal has them.
- `StoragePath`: workspaces and build output; outside the repository by default.
- `GitExecutable`, `DotNetExecutable`, `ServerLocalRepositoryRoots`.

The routes also need the host's management key (`Elsa:ModuleManagement:ApiKey`, sent as
`X-Elsa-Module-Management-Key`): without a configured key they answer 404, with a wrong or missing header 401.
