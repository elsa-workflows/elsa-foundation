# Verify 1267

Run from the repository root after implementation. Proposed commands and fixtures become available with their owning tasks.

1. Run `python3.14 -m unittest discover -s tools/ci -p 'test_module_layout.py'`. Confirm isolated positive and negative path cases.
2. Run `dotnet test tests/Architecture/Analyzers/Tests/Elsa.Architecture.Analyzers.Tests.csproj` and `dotnet test tests/Architecture/Boundaries/Tests/Elsa.Architecture.Boundaries.Tests.csproj` for semantic and direction controls. Run the affected Core tests as well.
3. In a disposable test tree compare two revisions with `python3.14 tools/ci/module_layout.py --base <base> --head <head>`. Keep a legacy Models folder and introduce a wrong namespace elsewhere. Expect just the latter in change mode. Confirm both in the full evaluation.
4. Repeat with a valid local group, an aliased endpoint and a supported contract. Match each finding to its subject. Confirm unchanged production paths and existing feature names.
