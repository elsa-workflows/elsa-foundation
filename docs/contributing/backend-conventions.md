# Backend conventions

Use these defaults when changing a capability. Start with the [architecture decision](../adr/0106-backend-capabilities-work-without-an-http-host.md)
and [review checklist](review-checklist.md) for boundaries, authorization and tests. Keep existing automated
checks in place until the replacement checks pass their regression tests.

[Check an ordinary PR](#verify-a-backend-change) · [Review a module migration](#review-a-module-migration)

## Trace an operation

Start with the method a caller needs. Keep related methods together. Separate a complex operation
when that makes its behavior easier to follow. Remove classes that only forward calls. Return the
natural value, use a nullable lookup for ordinary absence and introduce a specific outcome when
a caller must choose between several expected alternatives. Translate failures at the boundary.

Make explicit registrations useful to both embedded hosts and CShells. Apply defaults, application
configuration, explicit code and permitted shell overrides in that order. Validate before use.
Create an immutable trusted caller and tenant context at the operation boundary. A background scope
must establish its own authority. A correlation ID never grants access. Release scope-owned resources
at the end of each run and use durable execution where recovery is required.

Show one short plain DI example with optional HTTP and CShells additions. Document supported
customization, lifetimes and failures near the contract. Keep examples executable when practical.

## Declare a protected service

In an Elsa production project, put `[ProtectedService(typeof(ICatalogOperations), typeof(CatalogPolicy))]`
on the partial consumer interface. Give every operation one `[RequiresPermission("catalog:read")]` or
`[AllowAnonymousOperation]`. Match each operation’s parameter names, order, types and nullability in
the implementation contract and the policy’s `AuthorizeAsync` overload. The policy takes a permission
string first, then the operation parameters, including the final `CancellationToken`. Use a typed key
when two resources would otherwise share an ambiguous signature.

Register only the protected service for callers. Supply the selected implementation and scoped policy
when constructing it. Calling an operation checks access before invoking the implementation. Use
`Can` for a preview. Add `[GenerateTry]` for a single decision and a refusal result. Application errors
still propagate. The generator runs inside this repository. A reference to Identity Core alone does
not add enforcement.

## Keep data easy to reason about

- Share a model when meaning, lifetime and exposure coincide. Bind only writable inputs.
  Make omission, explicit null and replacement distinct where they have different effects.
- Use small positional records for obvious values. Prefer named `required` and `init` properties
  as shapes grow. Use classes for identity or mutable state. Remove meaningless default values.
- Keep secrets out of generated `ToString()`, structured log capture, exception details and telemetry.
  Exclude sensitive fields from list projections. Exercise redaction on success and failure. A safe string representation alone
  cannot protect a destructured object.
- Prefer local, handwritten conversions. Remove an injected mapper when it performs only a pure
  conversion. Put provider-specific mapping next to the provider.
- Return empty collections by default. Materialize read-only results before releasing the owning
  scope. Choose streaming or stronger immutability when the caller actually needs those guarantees.

## Read and write reliably

Use consistent paging defaults. Shared sorting and consolidated paging contracts in `Elsa.Primitives`
are planned. Align callers when those contracts land.
Use typed filters and focused projections from the owning Store. Keep `IQueryable` and provider
expressions private. Introduce a separate query service only for a clear consumer or read model.
Use offsets for ordinary lists and cursors for large or changing sets. Counts can be optional.
Filter and page at the store. Test the actual query and deterministic command budgets where relevant.

Cache only for a demonstrated need. Bound the cache and specify ownership, keys and invalidation.
Include tenant and visibility in the key when results depend on them. Keep cached types within
their permitted lifetime.

Order by explicit fields with a unique tie-breaker, such as creation time and ID. Include both
in the cursor and match the index and comparison rules. UUIDv7 does not replace a sort contract.
Use `IIdentityGenerator` during creation. Default to UUIDv7 for new ordinary identifiers.
Apply that default when migrating the [current design persistence registration](../reference/identity-generators.md#why-the-format-matters).
A capability with a documented need for compact IDs can select `Short` explicitly.

Keep partition-prefixed engine run references, partitioned actor addresses, deterministic identifiers
and identifiers fixed by a protocol in their required formats. Preserve routing and identity on retry. Compare opaque string IDs exactly. Use a composite reference for a meaningful
combination and a stronger ID type when confusion is a demonstrated risk. Centralize name
normalization in the owning capability. Test lookup, uniqueness and ordering across providers.

- For ordinary optimistic writes use opaque string `Revision` and `ExpectedRevision` values.
  The shared `ConcurrencyException` for stale writes is planned. Until it lands, keep the existing
  conflict signal and its translation. Keep business versions distinct.
- Identify the changes that must commit together. Let the provider commit atomically. Use a
  coordinator only where a shared transaction is warranted. Define recovery across resources.
- Use `IdempotencyKey` for operations at risk of duplicate effects. Scope by caller, tenant and
  operation, verify intent and authority, specify retention and commit the receipt with the change
  where possible. Do not retry a stale user edit. Reconcile uncertain commits before replay.
- Bound retries where safety is understood. Avoid automatic application-service retry decorators.
  Keep infrastructure retries separate from workflow execution retries.
- Inject `TimeProvider` into services. Pass timestamps into domain logic. Use controllable time
  in tests. Replace direct system clock reads when migrating ordinary backend code.

## Keep asynchronous behavior predictable

For ordinary backend code prefer `Task`. Retain `ValueTask` for framework requirements or measured
benefit. Offer optional `CancellationToken` parameters at public entry points. Require and propagate
tokens for cancellable internal work. Enforce CA2016. Respect durable acceptance and shutdown boundaries.

Use plain `await` in application code. Context-independent libraries use `ConfigureAwait(false)`.
Only those libraries may opt in to centrally configured, build-private `ConfigureAwait.Fody` per
project. Verify continuation behavior before removing explicit calls.

Keep `ConfigureAwait.Fody` off in kernel projects and in mixed projects containing any continuation-sensitive
path. This includes actor turns and graph continuations. Preserve existing `Task`, `ValueTask` and await
choices there unless a specific semantic requirement or measurement justifies a change. Verify scheduling,
ordering and recovery with focused tests, simulation and performance comparisons. A project-wide rewrite
cannot establish that each continuation is safe.

## Explain failures without leaking data

Log at the point that handles a failure. Remove catch-log-rethrow blocks without distinct diagnostic
value. Retain the audit path for security outcomes and preserve incidents. Use structured templates, PascalCase placeholders and
standard scopes and trace context. Enforce CA2254 and CA1727. Reserve generated logging for repeated
or frequent operations.

Instrument meaningful boundaries. Make per-activity tracing configurable. Keep high-cardinality IDs
out of default metrics. Require explicit configuration for additional detail and retain privacy limits.

## Keep contracts explicit

Use enums for closed sets and named strings for extensible or externally defined sets. Preserve
existing user values, payloads and deliberate formats. Follow the [HTTP binding rules](../adr/0068-first-party-rest-apis-use-aspnet-core-minimal-apis.md#binding-and-json)
for new contracts. Reject negative pages and nonpositive sizes. Cap oversized requests only under
an explicit contract. Verify the actual response for a granted operation, including its body and
status. Excluding one failure code can still allow a different failure to pass the test.

Use `System.Text.Json` with `JsonBaseline.Options` for ordinary data. Use `IPayloadSerializer` when
a domain payload requires its extra behavior. Preserve [carried JSON and hashing semantics](../serialization.md#json-rules).
For unloadable APIs, keep explicit module-owned JSON contexts and verify that caches release their
types. The proposed MinimalEndpoints analyzer should diagnose missing reachable metadata and offer
a code fix when the registration can be inferred safely. Verify published package support before
relying on a new analyzer or parser default.

## Verify a backend change

For an ordinary PR, run the tests for the behavior you changed. CI checks the layout and stored
data on the committed change. To see those results early, run these two commands from the
repository root after committing. Use your PR target in place of `origin/main` if it differs.

```sh
base=$(git merge-base origin/main HEAD)
python3.14 tools/ci/module_layout.py --base "$base" --head HEAD
python3.14 tools/ci/stored_data.py --base "$base" --head HEAD
```

The layout check resolves each declaration to its nearest project. Read the path, owner, rule
and proposed repair together. A move can carry an old finding once. An extra copy or a new
namespace mismatch still needs attention. Investigate any missing owner.

Before moving an activity, check [how its type key is assigned](../adr/0101-unobtrusive-activities-on-the-kernel.md#1-one-class-per-activity).
Renaming a class or changing the first part of its assembly name can change a key inferred by
convention. Compare the effective keys, inputs and outputs. Preserve a published key explicitly
when required. Follow the [stored data rules](../serialization.md#json-rules) for intentional changes.
When renaming a store or serializer, also check [the column mappings](../../foundation/Persistence/tests/EntityFrameworkCore/Migrations/Tests/StoredData/StoredColumns.cs).
These tests can look up serializer options by type and member name. Update the lookup and
verify the stored shape even if the schema stays the same.

## Review a module migration

When reviewing a module migration, use the coverage report to check affected callers and
tests across the whole module. From a clean checkout, compare the change and both full
inventories with the same version of the tools. Use your PR target in place of `origin/main`
if it differs.

```sh
base=$(git merge-base origin/main HEAD)
results=$(mktemp -d)
python3.14 tools/ci/backend_coverage.py --base "$base" --head HEAD --json > "$results/change.json"
python3.14 tools/ci/backend_coverage.py --full --head "$base" --json > "$results/base.json"
python3.14 tools/ci/backend_coverage.py --full --head HEAD --json > "$results/full.json"
```

Without supporting results, each coverage command returns **2**.
Inspect `incomplete` first. **1** means the inputs were complete but findings remain open.
**0** means the checks for that scope are clear. A clean change leaves the rest of the backend
unassessed. Secrets acceptance and release approval have separate criteria.

Full mode includes unchanged findings and projects outside the solution.

Compare each shared test fixture in `base.json` and `full.json`, including those under `tests/`
and `hosts/tests/`. The `projects` field lists enclosing projects or, if there are none,
the projects that explicitly link the file. `linkedConsumers` lists any additional test projects
that link it. Adding or removing a link can change the report even when the file stays the same.
For engine, foundation and module tests, also check `linkedOwners` in the layout JSON
(add `--json` to the layout command). Match each unconditional, literal `Compile Include`
to its project, including each file in a semicolon-separated list. Each consumer can give the
file a different logical folder through `Link` or `LinkBase`.
Check uncertain or conditional membership with `dotnet msbuild <project> -getItem:Compile`
for each affected configuration.

### Check layout, dependencies and authorization

Run the repository checks on the same revision as the report. The layout fixtures distinguish
an acceptable local `Management/Models` group from a project-wide `Models` folder. The analyzer
fixtures also exercise aliases, qualified calls, private access and generic operation names.
Running the fixtures proves the checks work. Inspect the affected project's own diagnostics
and references to see whether its code complies.

```sh
python3.14 -m unittest discover -s tools/ci -p 'test_module_layout.py'
bash tools/architecture/restore-ci-project-graph.sh --locked-mode
dotnet test tests/Architecture/Analyzers/Tests -c Release --no-restore
dotnet test tests/Architecture/Boundaries/Tests -c Release --no-restore
dotnet test tests/Architecture/Tests -c Release --no-restore
```

To see the informational architecture diagnostics, capture one project's compiler log.
Build its dependencies first so a reference cannot overwrite the same file. For example, run

```sh
project=modules/Secrets/src/Elsa.Secrets/Elsa.Secrets.csproj
dotnet build "$project" -c Release --no-restore
dotnet build "$project" -c Release --no-restore --no-dependencies --no-incremental \
  "-p:ErrorLog=$results/secrets.sarif%2cversion=2.1"
```

Look for `ELSAARCH` in the SARIF results. Check the source location, caller and referenced
symbol. A successful build can still identify a private dependency or an uncertain owner.
Check that the analyzer ran before treating an empty report as evidence.

The coverage command does not read the SARIF log. Include each in-scope diagnostic in
`checks["semantic"].findings`. Record the repository-relative `path`, owning project path
in `owner` (or `null` if unresolved), `rule`, `subject`, `observed` problem and repair `advice`.
Use an empty list only after verifying that no such diagnostics remain. For a change, compare
both revisions with the same analyzer. Match each prior finding at most once by rule, mapped
symbol and offending value. A move can carry an old finding, but a new violation at the
destination still counts. Include all diagnostics in full mode.

Compare the compiled references with the restored Debug and Release graphs. A direct DLL
reference can introduce a web dependency through another Core or Primitives assembly. Each
caller needs its own check. A dependency allowed for a legacy caller does not transfer to a new one.

Check the consumer's installed graph separately. The
[isolated example](../../tests/Architecture/Fixtures/EmbeddedOperations/README.md) runs with
only the .NET runtime. Its two web-dependent controls must fail for the expected reason.
The example resolves the compiler and evaluator through the installed Core package’s
`AddDecisions()` registration. Keep the implementation and its registration out of the consumer.

For a protected interface, show what the caller resolves and test denial before mutation
with the ordinary and replacement implementations. Run the same operation through HTTP.
A partial declaration or a generated filename cannot establish protection. The rotation example
uses a test-only generator. Its proof covers only the exact fixture inputs. Repeat those checks
against the actual capability when it migrates.

To check a protected interface, supply the dedicated passing TRX from the trusted application
test run with `--protected-results <head.trx>` on the layout command. Include
`--base-protected-results <base.trx>` in a comparison when the base already has a verified
boundary. This lets the check report a lost protection even if the interface name stays the same.
An ordinary test run without the operation observations cannot establish an exemption.

For a rename, record the old and new project, fully qualified interface and method side by
side. Compare the permissions and tests for each pair. The check can see a removal and an
unrelated addition. A new name listed in `EXTENSION_POINTS.md` may pass layout with no
authorization evidence. Verify the new operation independently. Flag any intentional removal
for review.

Before introducing a protected service, wire its application tests into CI. Test the actual
commit CI compares, including the merge commit for a pull request or merge queue entry.
Use the base commit's own results when it already contains a protected service. Do not reuse
a result from the source branch or relabel an earlier run.

After asserting effects, each of four distinct tests writes `Elsa.ProtectedOperation`, one
space and a JSON object on the same line. Include the tested commit in `head`, `scope` set to `production`, the
owning project path in `project`, the fully qualified `contract` and the declared method in
`operation`. Pair each `registration` (`default`, `replacement`) with each `outcome` (`granted`,
`denied`). Record the observed counts in `authorizations`, `invocations` and `mutations`.
Keep caller data and secret values out of the report. Inspect the tests and the build that
produced the artifact. The layout check only establishes a reason for the interface. Check
every operation's policy, HTTP behavior and failure paths separately.

Keep the layout report and TRX together. Pass the same result files to the coverage command
when reviewing that boundary. Include the application test proof under
`checks["protected-operations"]`. Record the dependency graph under `checks["core-dependencies"]`
and the clean installation under `checks["installed-consumer"]`. Keep any finding about a lost
protection visible until the authorization checks pass on the current revision.

### Trace a caller

Suppose you change [the Secrets list response](../../modules/Secrets/src/Elsa.Secrets/Management/List/ListSecretsResponse.cs).
Follow [the operation](../../modules/Secrets/src/Elsa.Secrets/Management/List/ListSecretsEndpoint.cs)
through [the Studio client](../../modules/Secrets/studio/Elsa.Studio.Secrets/Client/src/secretsApi.ts)
to [the cached pages](../../modules/Secrets/studio/Elsa.Studio.Secrets/Client/src/secretLists.ts).
The client reads `totalCount`. The [page tests](../../modules/Secrets/studio/Elsa.Studio.Secrets/Client/src/__tests__/secretsPage.test.tsx)
use a mock that supplies the count. They exercise pagination, deletion across pages and a failed
refresh. In the composed host, inspect the real list response and verify that `totalCount`
matches the full filtered result. Load a second page, delete a matching disposable secret and
check the count after refreshing.
Confirm that another tenant's items stay hidden. Use synthetic data. Never retain a secret value as evidence.

Inspect `requiredSubjects` for both client and Studio coverage even when no TypeScript source changed.
An API can reach Studio through its shared SDK. The check follows names in endpoint and JSON
declarations to nested types, including qualified names, imports and file-local aliases.
Confirm the actual callers, especially when global imports, generated members or namesakes
make it difficult to identify the contract from source alone.
Run `pnpm --dir studio --filter @elsa-workflows/studio-secrets test` with the workspace installed.
Compare the wire contract and any generated clients. Keep the composed-host journey and its
[visual evidence](studio-ux-acceptance.md) separate from the unit tests.

### Reproduce a review

Run `python3.14 -m unittest discover -s tools/ci -p 'test_backend_coverage.py'` to exercise the
[executable examples](../../tools/ci/test_backend_coverage.py) against temporary Git revisions.
The examples show an open finding, a clean result, a missing check, a project split and a case
whose provider changes. The example receipts are synthetic. Remove the semantic result from a
complete example and rerun it. An empty findings list must still produce an incomplete review.

For real results, rerun the same command that produced the inventory with
`--evidence <results.json>`. Match `mode`, `base`, `head` and `ruleSet` from that inventory.
The reporter hashes the tools in the checkout that runs it. If `ruleSet` differs for the same
revisions, check which version of the tools produced each result and rerun them together.
Record each check under `checks` with its exact `head`, `status`, positive `examined` count,
`proof` and the `subjects` actually covered. Follow the proof to the run or artifact. A reviewed
`inapplicable` result needs a reason, reviewer and proof. It is valid only in a change report
for a risk check with no required subjects and no findings. The eligible checks are `hosts`,
`execution`, `performance`, `providers`, `generated-clients` and `studio-journeys`.

Repeat the check after a fix. For a justified finding, use
`reviews[findingId]` with `status` set to `justified`, the exact `head`, a `reason`, the
`reviewer` and the supporting `proof`. The justification expires when the subject changes.

Under `tests`, group discovery results by commit and suite. Preserve parameterized case names,
counts, skips and the discovery artifact. For .NET results, keep the test ID and the display
name together. The runner can shorten different inputs to the same name or reuse a test ID
across a theory. If both collide, make the cases independently discoverable before comparing
them. A row number or a run-specific execution ID cannot identify a case across revisions.

Compare both revisions in change mode. Map moved or split projects under `projectChanges`.
For a changed case, record the `risk`, `input` and `assertion` under the suite's `observations`
at both revisions, even if the case name stays the same. Each observation lists the `cases`
it covers. Distinguish providers so a switch from SQLite to MySQL cannot hide lost coverage.

Group related removals in a single entry under `retirements`. Give the `behavior`, a link to
`proof` and every removed `suite::case` under `removed`. Record the original observations at
the base for every removed case. Under `survivors`, list passing `suite::case` IDs whose
observations at the new revision cover every original `risk`, `input` and `assertion` triple
exactly. For a deliberately retired behavior, supply a `decision` explaining why in place of
`survivors`. Unchanged cases need no written justification.
