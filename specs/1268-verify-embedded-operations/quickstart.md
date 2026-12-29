# Verify 1268

Run from the repository root after implementation. Proposed commands and fixtures become available with their owning tasks.

1. Run `bash tools/architecture/restore-ci-project-graph.sh --locked-mode` to restore separate Release and Debug graphs. Then run `dotnet test tests/Architecture/Tests/Elsa.Architecture.Tests.csproj -c Release --no-restore --filter 'FullyQualifiedName~Core_projects|FullyQualifiedName~CoreDependency|FullyQualifiedName~EmbeddedOperations|FullyQualifiedName~PermissionAuthorizationBoundary'`. Check discovery of the direct DLL and helper cases alongside the restored graphs, registration and outcome cases.
2. Restore the fixture from locally packed artifacts in an isolated directory and package cache. Publish and start the consumer in a .NET-only environment. Inspect runtime assets and installed frameworks. Repeat with a direct framework reference and one hidden by a helper. Both negative controls must identify the edge.
3. Run the operation table under default and replacement registration, embedded and HTTP, with a second tenant. Compare counts, exact responses and sanitized logs. Compile the invalid variants independently.
4. Remove one known path in a fixture and add another, then restore the removed path against the reduced baseline. Reject both changes. Record the real graph separately and require actual package and generator evidence before making a production claim.
