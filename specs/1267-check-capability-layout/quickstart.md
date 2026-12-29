# Verify 1267

Run from the repository root after implementation. Proposed commands and fixtures become available with their owning tasks.

1. Run `python3.14 -m unittest discover -s tools/ci -p 'test_module_layout.py'`. Confirm isolated positive and negative path cases.
2. Run `dotnet test tests/Architecture/Analyzers/Tests/Elsa.Architecture.Analyzers.Tests.csproj` and `dotnet test tests/Architecture/Boundaries/Tests/Elsa.Architecture.Boundaries.Tests.csproj` for semantic and direction controls. Run the affected Core tests as well.
3. In a disposable test tree compare two revisions with `python3.14 tools/ci/module_layout.py --base <base> --head <head>`. Keep a legacy Models folder and introduce a wrong namespace elsewhere. Expect just the latter in change mode. Confirm both in the full evaluation.
4. Repeat with a valid local group, an aliased endpoint and a supported contract. Match each finding to its subject. Confirm unchanged production paths and existing feature names.

5. Move a declaration with an existing naming finding between two fixture projects. Check that the full report reassigns it and change mode stays clear. Add an edge forbidden only at the destination and require that single new finding. Repeat with a copy and require the copy’s own finding.
6. Check engine Turns, actor Ownership and shared Graph continuations as valid concerns. Confirm that existing Graph root Models and Contracts are visible only in the full report and a newly introduced root group fails the change.
