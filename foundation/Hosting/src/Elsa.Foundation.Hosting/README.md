# Elsa Foundation Hosting

Reference `Elsa.Foundation.Hosting` to opt an existing ASP.NET Core application into Foundation's shell activation, retry, and Nuplane feature discovery. You do not need to reference `Elsa.Foundation.Host`.

```csharp
using CShells.AspNetCore.Extensions;
using Elsa.Foundation.Hosting;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddJsonFile("shells.json", optional: true, reloadOnChange: true);

builder.AddFoundationNuplane();
builder.AddFoundationShellHosting();

var app = builder.Build();
// Keep the application's existing middleware, authentication, and routes.
app.MapShells(); // Only needed if you want to serve shell HTTP endpoints.
app.Run();
```

Configure the package feeds and assembly loading under `Nuplane`, and shell blueprints under `CShells:Shells`. Relative directory feed paths use the application's content root. The `AddFoundationShellHosting` callback lets the application configure CShells, including routing and feature discovery from host assemblies.

Hosts that want the shared Nuplane feed and loading setup but own their own CShells profile can call `AddNuplaneHostIntegration(configuration)` and configure `NuplaneIntegrationOptions` separately. The optional configuration argument selects the settings root used for Nuplane feeds and reload notifications; when omitted, the builder's configuration is used.

Eager activation and automatic shell reload after package changes are enabled by default. A shell with the workflow engine on SQLite refuses a reload: see [What needs a restart](../../../../docs/host-feeds/updating-packages.md#what-needs-a-restart). To opt out, set `Elsa:Boot:EagerShellActivation:Enabled` or `Elsa:Shells:ReloadOnPackageChange` to `false`, respectively. Set `Elsa:Shells:ReloadOnSettingsChange` to `true` to also [reload when the settings files change](../../../../docs/host-feeds/updating-packages.md#reload-when-the-settings-change). The library configures none of the application's authentication, cluster membership, or key storage. While every thread of the .NET thread pool is blocked, for example by a database that doesn't answer, it raises the pool's minimum of threads and lowers it again afterwards. When the host stops, requests in progress get a third of `HostOptions.ShutdownTimeout` before their connections are closed, so that the shells have time to stop too. It maps nothing on its own; a host that wants the Foundation host surface opts in to each piece:

```csharp
const string HostOwner = "My.Host";

builder.AddFoundationShellHosting(shells => shells
    .WithWebRouting(options => options.ExcludePaths = ["/health/live", "/health/ready"]));

var app = builder.Build();
app.UseDatabaseOutageResponse(); // 503 instead of 500 when the database is away for a moment
app.MapFoundationHealth(HostOwner); // /health/live and /health/ready

// Reconcile packages, and reload the shells from the current configuration, behind a static API key that is read once at startup.
var moduleManagement = ModuleManagementOptions.Read(builder.Configuration);
if (moduleManagement.Enabled)
    app.MapModuleManagementApi(moduleManagement, HostOwner);
```

When the host itself keeps something in a database, such as cluster membership, register it in `AddHostPreparation`. Its hosted
services then start with the first shell activation. A database that is away leaves the host not ready, and it tries again, where
the generic host would end the process. Call it after `AddAuthentication`, which would otherwise read a key ring in that database
as the host starts:

```csharp
builder.Services.AddHostPreparation(services => services.AddConfiguredClusterMembership(builder.Configuration));
```

The module-management endpoints need `AddFoundationShellHosting()`, `AddNuplaneAdmin()` and the host's `ManualReconcileCoordinator` and `INuplaneAdminOperations` shared with shells, as `Elsa.Foundation.Host` composes them.

## Optional Attention

Host authors who previously registered `ShellActivationAttentionContributor` from
`Elsa.Foundation.Hosting` should enable `AttentionApi` from `Elsa.Attention.Api` and remove
the direct contributor registration. Upgrade the host and `Elsa.Attention.Api` together so the
feature can use the new shared activation tracker contract. If your feed inherits the sample
Foundation pins, select an Attention API version from the matching release before upgrading.
Enable `ModularityAttention` from the same package for catalog and schema diagnostics.
