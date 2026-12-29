# Embedded operation fixtures

The isolated consumer uses a fresh directory, local package feed and package cache. Its only Elsa reference is the locally packed `Elsa.Decisions.Core`. It evaluates synthetic data with ordinary scoped DI. Until the default ships in Core, compile the three unmodified evaluator sources from `modules/Decisions/src/Elsa.Decisions` in the fixture. The result demonstrates the proposed placement. It cannot certify the as-shipped default or production registration. Verify the published runtime requirements separately from the restored source graph.

Use a separate trusted caller for each rotation case. The host supplies the authenticated identity, active tenant and grant set. The test owns tenants `north` and `south` and a synthetic resource in `north`. Use an anonymous caller, a caller without the grant, a granted caller in the resource tenant and a granted caller in the other tenant. Payload fields never establish identity or grant access. Keep negative declarations in compiler inputs outside production globs. Verify a fresh mutation log and authorization count for each case.

## Run the isolated consumer

Build the architecture tests in Release after running `tools/architecture/restore-ci-project-graph.sh --locked-mode`. Pack the five local libraries into a new directory. Include the versions of Microsoft.Extensions.DependencyInjection and Microsoft.Extensions.DependencyInjection.Abstractions selected by the locked restore. Supply a separate `dotnet` executable whose `--list-runtimes` lists only Microsoft.NETCore.App 10. Run from the repository root with `FEED` and `RUNTIME_HOST` set to absolute paths.

```sh
for project in foundation/Primitives/src/Primitives foundation/Pipelines/src/Core \
               foundation/Events/src/Core foundation/Serialization/src/Core modules/Decisions/src/Core
do
    dotnet pack "$project" -c Release --no-build -o "$FEED"
done
python3.14 -m unittest discover -s tests/Architecture/Fixtures/EmbeddedOperations/Consumer -p 'test_verify.py'
python3.14 tests/Architecture/Fixtures/EmbeddedOperations/Consumer/verify.py --feed "$FEED" --host "$RUNTIME_HOST"
```

The example accepts an amount at the inclusive limit. Two separate consumers then require Microsoft.AspNetCore.App, one directly and one via a project reference. Both must fail at launch with that missing framework. The fixture checks the restored edge, published runtime requirements and actual launch for each case. Each temporary directory is removed at exit.

The clean example checks the package graph rooted at Decisions Core in both the restore and published manifests. Its small set of expected packages belongs to this fixture. A change to that set needs review. The consumer may supply the DI container. A path from Core back to that container fails, even if the same assembly was already in the output.
