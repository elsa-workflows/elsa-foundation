# AddElsa() fixed-tenant embedded preset

- **Status:** accepted ([#4147](https://github.com/elsa-workflows/elsa-foundation/issues/4147); [owner approval of the exact reviewed text](https://github.com/elsa-workflows/elsa-foundation/pull/4157#pullrequestreview-6202021480), 2026-12-05)
- **Date:** 2026-12-04 (reconciles the November 11 proposal)
- **Amended:** 2026-12-24, [decided by Sipke](https://github.com/elsa-workflows/elsa-foundation/issues/2570#issuecomment-8037286586): an embedded app applies its own migrations in a separate run, and starts
  without permission to create tables. It replaces the 2026-12-23 amendment, in which the CLI read the app's setup and which was never built.
  `MigrateElsaAsync` and the first slice of `AddElsa` (#6544) are implemented; see [What is built](#what-is-built).
- **Program:** [#4132](https://github.com/elsa-workflows/elsa-foundation/issues/4132), simplification #2559 / entry point #2570
- **Depends on:** the tenancy contract in [ADR 0097](../adr/0097-elsa-4-multi-tenancy-contract-level-scope.md), the existing host-auth design #4152 and the GA composition decisions in #5800.

The [December 3 scope](https://github.com/elsa-workflows/elsa-foundation/issues/4132#issuecomment-7379245975)
and [December 4 design answers](https://github.com/elsa-workflows/elsa-foundation/issues/4131#issuecomment-7423741697)
settle Q4 and Q5: use one fluent `AddElsa` entry point and hide the composition machinery from ordinary embedded-host setup.
Sipke is the sole architectural decision owner for this GA track. The owner accepted the exact reviewed text; public API
review, independent Code Review, required CI and branch protection remain applicable to delivery and subsequent changes.
This note specifies a target; it does not certify an implementation.

## Call shape and composition

One `AddElsa` builder under #2570, with a fluent `UseEmbedded` preset and provider choice. The default embedded preset
composes the full workflow backend for defining, publishing and executing Native and Flowchart workflows in-process.
It activates one configured tenant and requires no Elsa identity stores, separate server, `shells.json`, feature IDs or
CLI step from the host developer. Advanced hosts retain explicit feature/resource composition where supported.
This is the final GA preset. #4148 delivers the initial runtime registration, activation and opt-in API mapping;
#4150 and #4151 add and qualify the authoring/publication path. E-8 completes the host-controlled lifecycle policy.
These remain independently reviewable slices under their existing owners.

Target `Program.cs` registration and optional API mapping (the host has already registered its own authentication,
explicit Elsa authorization bridge and any application services; the exact bridge call is #4152's reviewed concern):

```csharp
using Elsa.Hosting;
var builder = WebApplication.CreateBuilder(args);
// Host authentication and explicit Elsa authorization are configured here.
builder.Services.AddElsa(elsa => elsa.UseEmbedded().UseSqlite(builder.Configuration.GetConnectionString("Elsa")!));
var app = builder.Build();
app.UseAuthentication();
// Elsa tenant/permission integration point, as agreed in #4152.
app.UseAuthorization();
app.MapElsaApi(); // Optional; omit for an in-process-only backend.
if (args.Contains("--migrate-elsa")) { await app.MigrateElsaAsync(); return; }
await app.RunAsync();
```

The host can explicitly enable development initialization in `UseEmbedded` options. The default schema policy validates
a prepared store. The example is a target call shape, not a runnable application without host configuration and schema.
The reference app #4154 supplies the complete host-auth, migration, application endpoint and workflow examples.

**What the preset registers:**

- One CShells composition and activation lifecycle behind the builder; host services, configuration, tooling defaults,
  and routing integration are composed without requiring shell knowledge. Reuse an existing compatible composition
  rather than registering a second host/shell infrastructure. `shells.json` remains an advanced composition surface;
  the simple builder supplies the defaults in code.
- The current GA Actor Foundation-backed Design, Publishing and execution feature closure. The [classic profile reference](../reference/embedded-runtime-profile.md)
  documents `embedded-runtime@1` as immutable classic-runtime evidence. Do not repurpose it for the default kernel.
  Use the current composition catalog and #5800 to derive the reviewed GA preset; retain the `dotnet elsa composition`
  CLI for modular hosts and share its feature/resource authority. Host-specific feature IDs remain internal.
- One ordinary tenant scope, using the fixed-tenant resolver agreed under #4139 and #4156. `default` is the ordinary
  default tenant identifier and can be configured. Tenant-owned service scopes and background work use the same contract.
- Host-owned connection and provider configuration for the Elsa persistence resource; the preset owns Elsa's schema
  through the installed provider and kernel contracts. Required settings and signing material come from the host's
  configured sources under the feature's existing setting contract. Validate required configuration at initialization;
  the preset does not require classic-runtime-only setting paths.
- One activation service with explicit lifecycle policy, readiness reporting and actionable configuration errors (#4149).
  The app applies its own migrations (see [Migrations from CI](#migrations-from-ci)), so embedded apps declare no
  `EfToolingShellDefaults` composer.

## What is built

The [`Elsa.Hosting`](../../extensions/Hosting/src/Elsa.Hosting/README.md) package has `AddElsa`, `UseEmbedded`, `UseSqlite` and `UsePostgreSql`. It also adds
workflows and activities written in C# (`AddWorkflow`, `AddActivity`) and the typed `IWorkflowRunner` (#2590).
[`samples/HelloElsa`](../../samples/HelloElsa) uses it (#2570).

- **Activities come from the installed classes.** An embedded app has no designer yet, so it needs no authoring tables, and a changed
  workflow is recognized by its compiled content. The authoring path of #4150 and #4151 adds the tables when it needs them.
- **Both databases are in one package.** The runtime stores already bring every EF provider, so a package per database would save an app nothing.
- **Not built yet:** SQL Server and MySQL (they need the engine to support them, #7095), `MapElsaApi` with `Path` (#4148), `TenantId`,
  `PersistenceResource`, `ConnectionName`, `StartOnHostStart` and the configuration keys. An option is added when something reads it.

## Host middleware, authorization and dependency injection

The host owns authentication, routing/middleware order and the authorization pipeline. Endpoint mapping only registers
Elsa endpoints; it does not insert or replace host authentication/authorization middleware or switch the host's schemes.
For an Elsa request, routing identifies the endpoint, host authentication runs, Elsa establishes the authorized fixed-tenant
context, then authorization and the endpoint execute. #4152/#4153 define and review the explicit host-principal mapping,
Elsa permission evaluation and integration point. An exposed management surface requires its configured authorization.
A host-issued identity is not itself a grant of Elsa permissions. Internal identity stores remain optional for embedding.
In-process operations use the same fixed-tenant and explicitly authorized application service contract.

Existing host-registered domain services are available to custom activities through ordinary constructor injection.
The host owns its singleton instances. A request-associated operation uses the relevant host service lifetime; autonomous
or durable work establishes an appropriate fresh service scope on each execution, with the fixed tenant bound for that scope.
The scope owner disposes its scoped services; a durable suspension retains no scoped service instance. Internal composition
adapters may bridge lifetimes but must not require developers to register services twice or understand shell-specific sharing.
The host-service work under #4132 E-7 is a GA dependency; reuse #2587 and the existing hosted-activity support.

## Opt-in endpoints and Studio experiences

Registration alone contributes no public management route. `MapElsaApi()` explicitly exposes the backend API needed
by the host or optional separately hosted Studio, under a configurable prefix (`/elsa` by default). The host chooses
whether it needs API exposure. Embedded operational and authoring experiences are optional package contributions
with separately selected registration and route mappings:

| Selection | Outcome |
|---|---|
| Backend only | Full in-process define, publish and execute support; host controls its own application endpoints. |
| Backend API | Opt-in API surface for clients or separately hosted Studio. |
| Operations UI | Mount instance list, execution inspection, incidents and the supported recovery actions inside the host. |
| Authoring UI | Mount visual workflow authoring, validation, publishing and the associated authoring actions. |

The operations and authoring packages can each register and map the APIs needed by their selected experience, reusing
the same backend application/authorization contracts and route ownership. A mounted experience does not activate an
unselected UI; shared backend dependencies are registered once, and each shared API route has one effective mapping
even when multiple selected surfaces depend on it. No unrelated management routes are silently exposed.
The host chooses mount prefixes and permitted surfaces. A full Studio application remains an optional separate topology.
The existing #4132 E-6 work defines the concrete hosting and UI package integration; it must reuse the same composition
and backend contracts. Reference-app qualification inspects the actual mounted experiences and effective route selection.

## Persistence, migration and startup

`UseSqlite`, `UsePostgreSql`, `UseSqlServer` and `UseMySql` select the first-party provider for a named resource via
existing persistence configuration. Reuse the default kernel and its installed provider configuration. Prefer one host
connection/resource for the ordinary single-database preset where the qualified provider supports it; respect the
existing supported advanced resource splits. #6462 supplies the current PostgreSQL single-connection behavior.
The host owns selection and connection settings. Elsa owns its schemas and migrations. The four-provider acceptance
is coordinated through #6252/#6253 and the tenancy program; earlier classic embedded evidence is not GA kernel qualification.

- `ValidateOnly` is the default initialization mode: check the selected installed schema and required configuration;
  a missing/incompatible store prevents readiness and reports the appropriate next action. It covers the EF module
  tables and the workflow engine's own tables. It creates nothing, not even temporarily, so the app's database user
  needs no permission to create tables.
- `ApplyMigrations` is explicit opt-in for convenient development initialization. Production migration is an explicit
  host-controlled step before activation (see [Migrations from CI](#migrations-from-ci)).
- Automatic activation on host start is convenient and configurable. When disabled, the host explicitly starts Elsa
  using the lifecycle contract; readiness follows successful validation and activation. Host stop owns orderly termination.
  E-8 owns migration policy, explicit startup and readiness integration; #4149 owns understandable failure messages.

### Migrations from CI

The app applies Elsa's migrations itself. A deployment runs the app's own executable once with a switch of the app's choosing,
`--migrate-elsa` in the example above, and then starts the app normally. No tool has to be installed or told what the app uses.

- **`MigrateElsaAsync` migrates everything the app uses.** That is the stores the host owns, every EF module of every shell, and the
  workflow engine's own tables, all with the app's own settings and connections. On SQLite the engine uses its own file; on
  PostgreSQL it shares the runtime database by default.
- **It starts nothing.** No web server, hosted service, shell or workflow runs. The app's code before the call does run, so the
  settings it needs must be present.
- **It never reports a migration it did not do.** It refuses when Elsa is not enabled, when a shell names a feature the app does not
  contain, and when the app is already running.
- **It is safe to run twice, or from several replicas at once.** They wait for each other, and one that finds nothing pending changes nothing.
  A failure leaves the stores before it migrated; the next run continues.
- **The migration and the app can use different database users.** The migration runs with a user that may create tables. The app then
  starts under `ValidateOnly` with a user that may not. To switch users, the deployment sets whatever setting the app reads its
  connection from.

The `dotnet elsa persistence` CLI stays for modular hosts and for DBAs who want SQL scripts. It does not read an embedded app's setup.

`KernelPublishedExecuteTests.AppMigrations` proves this on PostgreSQL, with one shared database and with two: four replicas migrate at
once, then four start at once as a user that may not change the schema, and each runs a workflow.

## Public entry points and options

Names here are proposed API/design targets for reviewed implementation; preserve one builder and one persistence model.
Only host-author entry points and options are public; configuration, activation and tooling implementation types stay internal
(ADR 0080 D3). Package identifiers and concrete bridge/UI APIs retain the owning slice's reviewed public API decision.
The initial #4148 slice establishes the builder and runtime mapping without claiming the later authoring or lifecycle
acceptance; E-8 delivers the schema and manual-start options' full behavior.

| Type | Members #4148 establishes |
|---|---|
| `ElsaServiceCollectionExtensions` | `AddElsa(this IServiceCollection, Action<ElsaBuilder> configure)` |
| `ElsaBuilder` | `IServiceCollection Services { get; }`, `IConfiguration Configuration { get; }`; internal constructor |
| `ElsaEmbeddedBuilderExtensions` | `UseEmbedded(this ElsaBuilder, Action<ElsaEmbeddedOptions>? configure = null)` |
| `ElsaEmbeddedOptions` | `Path` (`elsa`), `TenantId` (`default`), `PersistenceResource` (`primary`), `ConnectionName` (`Elsa`), `SchemaMode` (`ValidateOnly`), `StartOnHostStart` (`true`); advanced shell name via existing composition configuration |
| `ElsaSchemaMode` | `ValidateOnly`, `ApplyMigrations` |
| `ElsaSqliteBuilderExtensions`, `ElsaPostgreSqlBuilderExtensions`, `ElsaSqlServerBuilderExtensions`, `ElsaMySqlBuilderExtensions` | `UseSqlite`, `UsePostgreSql`, `UseSqlServer`, `UseMySql` respectively, each accepting `ElsaBuilder` and the provider's connection string; contributed by its provider package |
| `ElsaMigrationHostExtensions` | `MigrateElsaAsync(this IHost, CancellationToken)`, which any CShells host can call too, and `AddElsaMigrations(this IServiceCollection)`, which `AddElsa` calls for the app |
| `ElsaEndpointRouteBuilderExtensions` | `MapElsaApi(this IEndpointRouteBuilder)`; maps selected backend API, without host middleware changes |

Config keys (defaults are in the table above) are `Elsa:Embedded:Path`, `Elsa:Embedded:TenantId`,
`Elsa:Embedded:PersistenceResource`, `Elsa:Embedded:ConnectionName`, `Elsa:Embedded:SchemaMode`,
`Elsa:Embedded:StartOnHostStart`, and the existing
`ConnectionStrings:{name}`, `Elsa:Persistence:DefaultResource` and `Elsa:Persistence:Resources:{name}` provider and
connection-name settings. The preset uses those resources rather than inventing a second connection model. The builder
and file configuration share one effective selection. E-8 adds the reviewed explicit activation/readiness contract;
#4152/#4153 own the host-auth extension; E-6 owns the optional UI registration/mapping extensions. Those slices must
work with the same builder, and their final public shapes are reviewed before implementation.

## Scenario packages, delivery and qualification

Compose a workflow backend scenario package (Design, Publishing and Runtime plus the required shared contracts); provider
packages contribute the selected relational persistence implementation. Optional operations and authoring UI scenario
packages carry their required client/server dependencies and enable only their chosen surfaces. Keep exact package
names and versions provisional for release review. Reuse #1959/#5800 composition and #2085's release manifest; do not
create a second Essentials product distribution. The packages must be usable without a Packboat or separate Studio host.

Use existing #4148–#4153 and #2570/#2587/#2590 for backend, code-first workflow and authentication; E-6/E-7/E-8
and #4154/#4155 cover mounted UI, host services, lifecycle and the reference application. The
[integrated dependency and acceptance handoff](https://github.com/elsa-workflows/elsa-foundation/issues/4131#issuecomment-7424819207)
records the implementation sequence. The first registration slice verifies the host's own routes remain unaffected,
the unmapped management routes are absent, and the explicitly mapped `/elsa/capabilities` requires authentication.
Final acceptance uses the exact GA artifacts: a fresh ASP.NET Core app registers Elsa,
initializes under host control, authors, publishes, runs and resumes after restart; host authentication, selected surfaces,
custom host services and readiness work in the composed host. Qualify the supported configurations on all four relational
providers, verify optional separately hosted Studio and both selectable mounted experiences, and retain evidence of
Workbench and Foundation.Host behavior. No full in-process Studio, multi-tenant embedding, database-per-tenant or
third-party provider API is required for GA. No implementation or package release is claimed by accepting this note.
