# Extension points - Modularity domain

The Modularity API feature owns the shell feature-management and host module-management surfaces.

## Host module-management endpoints

`AddElsaModuleManagement` and `MapElsaModuleManagement` from
`Elsa.Modularity.Api.ModuleManagement` opt an ASP.NET Core host into Studio's server module-management
surface at `/_elsa/module-management`. The registry reports the host owner, configured host identity, active
packages and feature catalog. Every route uses `ManagementApiKeyAuthentication` and the
`Elsa:ModuleManagement:ApiKey` setting.

A custom host can compose the surface like this:

```csharp
builder.Services.AddElsaModuleManagement(options => options.HostOwner = "MyElsaHost");
// Compose Nuplane admin operations and share their root instances with CShells as required by the host.
var app = builder.Build();
app.MapElsaModuleManagement();
```

The host remains responsible for Nuplane's admin integration and for sharing
`ManualReconcileCoordinator` and `INuplaneAdminOperations` with shell containers when requests can resolve
through CShells. The extension adds the feature catalog, registry service and no-op defaults for the host-level
shell configuration and reload contracts; earlier host registrations are preserved.
`ModuleManagementApiOptions` controls `HostOwner` (defaults to the ASP.NET Core application name), `HostId`,
`HostDisplayName` and `ConfigurationFileName`.

## Requested and runtime features

`GET /modularity/features` keeps configured feature IDs in the catalog even when their assemblies are
not loaded or their names are unknown. `enabled` describes the requested configuration; `runtimeAvailable`
reports whether the runtime catalog supplied a live descriptor, including for known but disabled features.
An enabled row with `runtimeAvailable: false` identifies a request that the lenient shell composition
skipped. Package-manifest metadata alone does not make a feature available at runtime.

This is distinct from `availability`, which reports schema dormancy for enabled runtime features. A live
descriptor does not prove successful activation or readable schema. The ordinary readiness endpoint can
still return 200 for a shell with skipped feature requests; use the catalog flags to detect that degradation.

## Overridable contracts

| Contract | Default impl | Override when |
|---|---|---|
| `IShellFeatureConfigurationStore` | `JsonShellFeatureConfigurationStore` (`Elsa.Modularity.Api`) | The host stores shell configuration somewhere other than `shells.json`. |
| `IShellReloader` | `ShellReloader` (`Elsa.Modularity.Api`); a failed reload returns 0 and is logged at Error with its cause (the previous generation keeps serving); only CShells' "Configuration changed … Retry activation or reload." refusal, raised when the file watcher's reload lands during composition, is retried, at most three attempts in all, each after a 300 ms pause | The host needs custom reload semantics or shell inference. |
| `IRuntimeFeatureCatalogAccessor` | `RuntimeFeatureCatalogAccessor` (`Elsa.Modularity.Nuplane`) | The host uses another runtime catalog source instead of CShells feature assembly providers. |
| `IRuntimeFeatureCatalogRefresher` | `RuntimeFeatureCatalogRefresher` (`Elsa.Modularity.Nuplane`) | The host needs custom refresh/reload reporting semantics. |

## Host diagnostics contract

`IShellActivationDiagnostics` exposes safe metadata for activation failures that have not recovered.
Foundation Hosting supplies its shared tracker as a singleton. The optional Attention API uses it
to report failed activations.

## Activation context preparation

`IFeatureActivationContextPreparer` (`Elsa.Modularity.Core`) is the single replacement seam for preparing
the current and candidate activation context before ordinary guards run. The Nuplane default
implementation passes the existing context through. A host opting into EF persistence resources uses
`AddEfPersistenceResources` from `Elsa.Modularity.EntityFrameworkCore`, which replaces that default with the
resource-aware preflight and requires the host's declared defaults composer. This service is not an
ordered collection of guards or mutating preprocessors.

`FeatureManagementService` invokes preparation after request validation and secret restoration, then runs
the existing `IFeatureActivationGuard` loop only when preparation succeeds. For applicable resource-mode
intent, the EF preparer refuses before every ordinary guard, save, catalog refresh, or shell reload; the
existing API reports the refusal as HTTP 409. The legacy feature editor remains a legacy editor: change
resource/default/binding configuration through its authored source and reload explicitly. When no
resource applies, existing legacy guard and save behavior continues. See the
[runtime and management contract](https://github.com/elsa-workflows/elsa-foundation/blob/2e994579112fb01293ac4055591416990131a8bb/specs/173-shared-persistence/contracts/runtime-management.md#mandatory-management-preparation-seam)
for current/candidate evaluation, refusal semantics, and limits.

## Implementable contributor interfaces

| Contract | Purpose |
|---|---|
| `IFeatureCatalogContributor` | Adds runtime, package, or host-specific metadata to the feature catalog returned by `IFeatureManagementService`. |
| `IFeatureActivationGuard` | Refuses an apply request before `FeatureManagementService.ApplyAsync` saves it. Every registered guard runs after the request is validated and before the save, so a refusal leaves `shells.json`, the runtime catalog and the shells untouched, and surfaces as an HTTP 409. A guard must keep the request's restored secrets - connection strings above all - out of its refusal, out of any exception, and out of any log (spec 171 FR-059-FR-061, ADR 0076 D9). |

Known default contributors:

- `RuntimeFeatureCatalogContributor` - merges CShells runtime feature descriptors discovered from public feature assembly providers.
- `PackageManifestFeatureCatalogContributor` - merges Nuplane package manifest metadata and feature settings.
- `FeatureAvailabilityCatalogContributor` (`Elsa.Modularity.Api`) *(cross-domain)* - sets each enabled feature's `Availability` (spec 182, FR-009): available, or dormant with a reason per unmet `[RequiresSchemaVersion]` requirement its class declares, asked of the shared `ISchemaDormancyCheck` (`Elsa.Cluster.Core`). `AddModularityApi` registers the contributor after the runtime contributor, which supplies each feature's class, but composes no check itself: a host composes the default by calling `AddEfSchemaReadability()` or `AddEfSchemaDormancy()` (`Elsa.Cluster.Readability`), or `TryAddSchemaDormancyCheck()` directly for a check with no EF-backed observation source. Without one of those calls the contributor resolves no `ISchemaDormancyCheck`, so every declared requirement reads `NotObserved` and is refused and shown as dormant, never available. `ModularityAttentionContributor` from [Elsa.Attention.Api](../../../../modules/Attention/src/Api/EXTENSION_POINTS.md) turns a dormant feature into an `Info` Attention item and a schema family whose writes the host refuses into a `Critical` one.

Known activation guards:

- `EfPendingMigrationActivationGuard` (`Elsa.Modularity.EntityFrameworkCore`) *(cross-domain)* - refuses a feature whose `[UsesEfModule]` module has a pending migration while the host runs `Elsa:Persistence:EntityFramework:Migrate:Policy=Validate`, naming the `dotnet elsa persistence` command to run. Composed with `AddEfPendingMigrationActivationGuard()`; a host that composes no guard keeps the older behaviour, where the shell's own validate check refuses after the save.
