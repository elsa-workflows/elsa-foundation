# Modules

Each folder holds a module. A module can expose several related capabilities.

```
modules/<Name>/
  src/     the backend, one folder per project
  studio/  its Studio screens, where it has any
  tests/   tests of that backend
```

- A project's folders under `src/` and `tests/` are parts of its name, so the name says where it is.
- Put behavior, ordinary defaults and plain DI in Core. Keep HTTP in an optional Api and shell composition
  separate. Use the same capability name in Core, Api and tests. Keep small capabilities flat. Group
  operations or related types locally when helpful ([ADR 0103](../docs/adr/0103-modules-use-vertical-slices-and-the-engine-uses-ports-and-adapters.md)).
- A module uses `foundation/`, `engine/`, and the `.Core` project of another module. `Elsa.Architecture.Boundaries.Tests`
  fails on anything else and lists the reviewed exceptions.

## Add a module

1. Create `modules/<Name>/src/<Project>` and add the project to `Elsa.Server.slnx`. Everything that lists projects by
   folder (the build, packaging, maps and test selection) finds it by its path.
2. Put a test project in `tests/` and add it to a tier in `tools/ci/test-tiers.json`.
3. Describe what others can replace or contribute in an `EXTENSION_POINTS.md` beside the project.
