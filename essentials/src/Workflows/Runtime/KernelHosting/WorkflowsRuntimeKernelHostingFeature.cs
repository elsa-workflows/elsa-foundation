using System.ComponentModel;
using System.Data.Common;
using CShells;
using CShells.AspNetCore.Features;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.ActorFoundation.Hosting;
using Elsa.Api.AspNetCore;
using Elsa.Foundation.Identity.Authorization;
using Elsa.Foundation.Identity.Core.Authorization;
using Elsa.Modularity.Core.Models;
using Elsa.Workflows.Runtime.Api.Authorization;
using Elsa.Workflows.Runtime.Api.Handlers;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Executions;
using Elsa.Workflows.Runtime.Services.Triggers;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Runtime.KernelApi;
using Elsa.Workflows.Runtime.KernelHost;
using Kernel.Durable;
using Kernel.Foundation.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>Runs the default Foundation shell's published workflows on the built-in Actor Foundation.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Workflows")]
[ManifestFeatureCategory("Runtime")]
[ShellFeature(
    name: FeatureName,
    DisplayName = "Workflows Runtime Kernel Hosting",
    Description = "Runs published Native and Flowchart workflows on the built-in Actor Foundation. Enable on the default shell at host startup.",
    DependsOn = new object[] { WorkflowsRuntimeKernelRetainedApiFeature.FeatureName, "KernelActivitiesHttp", "JavaScriptJintEngine", "Tasks" })]
public class WorkflowsRuntimeKernelHostingFeature : IWebShellFeature, IPostConfigureShellServices
{
    public const string FeatureName = "WorkflowsRuntimeKernelHosting";

    internal virtual string SelectedFeatureName => FeatureName;
    internal virtual bool RequiresHttp => true;
    internal virtual bool RequiresScheduleActivities => false;

    [ManifestSetting(DisplayName = "Actor Foundation", Description = "Select the Actor Foundation implementation. This host provides BuiltIn.",
        Category = "Runtime", DefaultValue = "BuiltIn")]
    public string Foundation { get; set; } = "BuiltIn";

    [ManifestSetting(DisplayName = "Provider", Description = "Use SQLite or PostgreSQL for the built-in Actor Foundation.", Category = "Persistence", DefaultValue = "SQLite")]
    public string Provider { get; set; } = "SQLite";

    [ManifestSetting(DisplayName = "SQLite file", Description = "Path to a dedicated local SQLite kernel database. Relative paths are resolved against the process working directory, and the parent directory must already exist.", Category = "Persistence")]
    public string? SqlitePath { get; set; }

    [ManifestSetting(DisplayName = "PostgreSQL connection string",
        Description = "Connection string to the PostgreSQL kernel database. Leave empty to share the Runtime store's PostgreSQL connection, which lets published starts commit atomically.",
        Category = "Persistence", Secret = true)]
    public string? PostgresConnectionString { get; set; }

    /// <summary>Unset: on when Runtime and the kernel share one connection string on a store that supports it (PostgreSQL).
    /// True refuses startup otherwise.</summary>
    [ManifestSetting(DisplayName = "Atomic admission",
        Description = "Commit executable protection and a published start together. Unset turns it on when Runtime and the kernel share one connection string on PostgreSQL; false turns it off.",
        Category = "Persistence")]
    public bool? AtomicAdmission { get; set; }

    /// <summary>Unset: follows <see cref="AtomicAdmission"/>. True requires it.</summary>
    [ManifestSetting(DisplayName = "Atomic first turn",
        Description = "Run the first turn of an eligible published Balanced workflow on a local owner and commit it together with executable protection. Unset follows atomic admission.",
        Category = "Persistence")]
    public bool? AtomicFirstTurn { get; set; }

    /// <summary>One to four. Unset: four with the atomic first turn, else one. More than one requires the atomic first turn.</summary>
    [ManifestSetting(DisplayName = "Atomic first-turn local owners",
        Description = "Run several independent owners in this host for the atomic first turn. Unset runs four with the atomic first turn, one without it.",
        Category = "Performance")]
    public int? AtomicFirstTurnOwners { get; set; }

    /// <summary>
    /// Unset or true: under load, the first turns that the local owners commit at the same time go in one transaction (group
    /// commit). A first turn that finds no commit in flight still commits at once. False commits each owner's first turns
    /// on their own. Applies with more than one local owner.
    /// </summary>
    [ManifestSetting(DisplayName = "Atomic first-turn group commit",
        Description = "Commit the first turns of the local owners together under load. Unset turns it on; false commits each owner's first turns on their own.",
        Category = "Performance")]
    public bool? AtomicGroupCommit { get; set; }

    // How many group commits may be in flight; for measurements only, so not a manifest setting.
    internal int? AtomicGroupCommitInFlight { get; set; }

    [ManifestSetting(DisplayName = "Tenant", Description = "The tenant bound to this shell's kernel ingress and reads.", Category = "Runtime", DefaultValue = "default")]
    public string Tenant { get; set; } = "default";

    [ManifestSetting(DisplayName = "Standalone trigger handoff",
        Description = "Bind standalone Event, HTTP, Timer and Cron sources to this shell with prepared Runtime persistence.",
        Category = "Runtime")]
    public bool PreparedStandaloneStarts { get; set; }

    /// <summary>Enables ordinary Actor user tasks for a shell with the durable task journal and authorized inbox.</summary>
    [ManifestSetting(DisplayName = "Actor user tasks", Description = "Enable Actor user tasks with a durable task journal.", Category = "Runtime")]
    public bool ActorUserTaskWaits { get; set; }

    /// <summary>Explicitly advances an existing, stopped Actor store to the current shipped format.</summary>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public bool UpgradeActorStoreFormat { get; set; }

    /// <summary>Private opt-in for qualifying standalone asynchronous HTTP fan-out.</summary>
    internal bool PreparedStandaloneHttpFanOut { get; set; }

    /// <summary>Private opt-in for qualifying responses to standalone HTTP sources.</summary>
    internal bool PreparedStandaloneHttpResponses { get; set; }

    [ManifestSetting(DisplayName = "Finished retention (seconds)", Description = "Minimum age for automatic deletion of finished runs. Leave empty to keep them.", Category = "Retention")]
    public int? FinishedRetentionSeconds { get; set; }

    [ManifestSetting(DisplayName = "Cancelled retention (seconds)", Description = "Minimum age for automatic deletion of cancelled runs. Leave empty to keep them.", Category = "Retention")]
    public int? CancelledRetentionSeconds { get; set; }

    [ManifestSetting(DisplayName = "Faulted retention (seconds)", Description = "Minimum age for automatic deletion of resolved faults. Leave empty to keep them.", Category = "Retention")]
    public int? FaultedRetentionSeconds { get; set; }

    [ManifestSetting(DisplayName = "Retention confirmation", Description = "Receipt from the retention policy preview for this tenant and store.", Category = "Retention")]
    public string? RetentionConfirmation { get; set; }

    public void ConfigureServices(IServiceCollection services)
    {
        if (!string.Equals(Foundation?.Trim(), "BuiltIn", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("This workflow host provides the BuiltIn Actor Foundation. Set Foundation to BuiltIn.");

        var publisherScope = PreparedStandaloneStarts ? EmbeddedTenant.Bind(Tenant) : null;
        var storage = KernelShellStorage.CreateBuiltIn(Provider, SqlitePath, PostgresConnectionString, publisherScope,
            ActorUserTaskWaits, UpgradeActorStoreFormat);
        // The settings that contradict each other or the store are refused here; the rest is decided at start, once the kernel
        // knows whether it shares the Runtime store's connection (KernelShellStorage.ResolveAtomicModeAsync).
        if (AtomicAdmission == true && (!storage.SupportsAtomicAdmission || !storage.TakesPreparedStarts))
            throw new InvalidOperationException("Atomic admission requires a kernel store that supports it (PostgreSQL) with protected published starts.");
        if (AtomicFirstTurn == true && (AtomicAdmission == false || !storage.SupportsAtomicAdmission))
            throw new InvalidOperationException(storage.SupportsAtomicAdmission
                ? "The atomic first turn requires atomic admission."
                : "The atomic first turn requires atomic admission, which requires a kernel store that supports it (PostgreSQL).");
        if (AtomicFirstTurnOwners is < 1 or > 4 ||
            AtomicFirstTurnOwners > 1 && (AtomicFirstTurn == false || AtomicAdmission == false || !storage.SupportsAtomicAdmission))
            throw new InvalidOperationException("One to four local owners can be selected, and more than one only with the atomic first turn.");
        storage.AtomicAdmissionSetting = AtomicAdmission;
        storage.AtomicFirstTurnSetting = AtomicFirstTurn;
        storage.AtomicFirstTurnOwnersSetting = AtomicFirstTurnOwners;
        storage.AtomicGroupCommit = AtomicGroupCommit ?? true;
        storage.AtomicGroupCommitInFlight = AtomicGroupCommitInFlight ?? Kernel.Foundation.Hosting.InlineRootRequests.DefaultGroupCommitInFlight;
        PreparedStandaloneHttpFanOut = storage.TakesRetainedHttpResponse;
        PreparedStandaloneHttpResponses = storage.TakesRetainedHttpResponse;
        ConfigureServices(services, storage, protectChildExecutables: storage.TakesPreparedStarts);
        services.TryAddScoped<IWorkflowExecutionPartitionAccessor, PersistenceWorkflowExecutionPartitionAccessor>();
        services.TryAddSingleton<IWorkflowExecutableInputValidator, WorkflowExecutableInputValidator>();
        services.TryAddSingleton<IRuntimeExecutionIdGenerator, RuntimeExecutionIdGenerator>();
        services.AddWorkflowTestRunTransport();
        services.TryAddScoped<IWorkflowStartDispatcher>(provider => provider.GetRequiredService<IWorkflowDirectTestRunDispatcher>());
    }

    public void PostConfigureServices(IServiceCollection services) =>
        services.TryAddSingleton<IWorkflowExecutableStartPolicy, AllowWorkflowExecutableStartPolicy>();

    internal void ConfigureServices(IServiceCollection services, KernelShellStorage storage, bool protectChildExecutables = false)
    {
        if ((PreparedStandaloneHttpFanOut || PreparedStandaloneHttpResponses) && !PreparedStandaloneStarts)
            throw new InvalidOperationException("Protected standalone HTTP requires the source-owned standalone handoff.");
        if ((PreparedStandaloneHttpFanOut || PreparedStandaloneHttpResponses) && !storage.TakesRetainedHttpResponse)
            throw new InvalidOperationException("Protected standalone HTTP requires committed root responses.");
        if (PreparedStandaloneStarts && !storage.TakesPreparedStarts)
            throw new InvalidOperationException("Prepared standalone starts require Foundation's protected root admission capability.");
        if (services.Any(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == typeof(KernelShellStorage)))
            throw new InvalidOperationException("The shell must select one Kernel hosting feature.");
        var tenant = EmbeddedTenant.Bind(Tenant);
        var testTenant = storage.TakesDirectTestRuns ? EmbeddedTenant.Isolate(tenant, "workflow-test-run") : null;
        var persistenceScope = new PersistenceScope(tenant.Tenant);
        var proposedRetention = new ActorRetentionWindows(RetentionWindow(FinishedRetentionSeconds, nameof(FinishedRetentionSeconds)),
            RetentionWindow(CancelledRetentionSeconds, nameof(CancelledRetentionSeconds)),
            RetentionWindow(FaultedRetentionSeconds, nameof(FaultedRetentionSeconds)));
        var retention = new KernelRetentionActivation(tenant, proposedRetention, RetentionConfirmation);
        services.AddSingleton(storage);
        if (storage.TakesUserTaskWaits)
        {
            services.AddSingleton(sp => new KernelUserTaskRuntime(storage, sp.GetRequiredService<IServiceScopeFactory>(),
                persistenceScope, tenant, sp.GetService<TimeProvider>() ?? TimeProvider.System,
                sp.GetRequiredService<ILogger<KernelUserTaskRuntime>>()));
            services.AddSingleton<IActorUserTaskRuntime>(sp => sp.GetRequiredService<KernelUserTaskRuntime>());
        }
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRuntimeActivityConsumerCapability, ActivityOutputIntrinsicCapability>());
        services.AddSingleton(new KernelOperatorIngress(storage.OpenOperatorsAsync, storage.ReadClockAsync));
        // A singleton, as the shell's KernelServing that holds it in its capabilities is: it keeps no state of a run, and each
        // run takes its services from a scope of its own (KernelShellRuntime.ScopedInstalledActivities).
        services.AddSingleton(sp => new InstalledActivities(sp.GetService<Elsa.Serialization.Core.IWellKnownTypeRegistry>()));
        services.AddSingleton(retention);
        services.AddSingleton(new ShellRestartRequirement(SelectedFeatureName));
        var httpSelection = new KernelHttpEndpointSelection(RequiresHttp);
        services.AddSingleton(httpSelection);
        var schedules = storage.TakesManagedSchedules;
        if (schedules) services.AddSingleton(new WorkflowScheduleCutoverClock(persistenceScope, storage.ReadClockAsync));
        services.AddSingleton(sp =>
        {
            var servesSchedules = schedules && (!RequiresScheduleActivities || sp.GetService<KernelWorkflowScheduleActivities>() is not null);
            return new KernelServing(cronError: servesSchedules ? CronosCalendar.Error : null,
                capabilities: new KernelHostCapabilities(Schedules: servesSchedules, Timers: storage.TakesTimers,
                    Children: storage.TakesChildren, SelfSends: storage.TakesSelfSends, HttpWaits: storage.TakesHttpWaits)
                {
                    HttpEndpoints = httpSelection.IsSelected(sp),
                    UserTaskWaits = storage.TakesUserTaskWaits,
                    Decisions = sp.GetRequiredService<IServiceProviderIsService>().IsService(typeof(Kernel.Native.INativeDecisions)),
                    HostedActivities = sp.GetRequiredService<InstalledActivities>()
                },
                publicationScope: persistenceScope)
            {
                ProtectsHttpStarts = storage.TakesPreparedStarts
            };
        });
        services.AddSingleton<IScheduleActors>(sp => sp.GetRequiredService<KernelServing>().Capabilities.Schedules
            ? new RuntimeManagedScheduleActors()
            : new UnavailableScheduleActors(KernelHostCapabilities.SchedulesUnavailable));
        if (storage.CanSharePublicationState)
            services.AddScoped<IWorkflowActivationRouteGuard, KernelPeerRouteGuard>();
        if (storage.TakesEventStarts)
        {
            services.AddSingleton(sp => new KernelEventPublicationRelay(sp.GetRequiredService<IServiceScopeFactory>(),
                new(persistenceScope, tenant.Tenant), tenant, sp.GetRequiredService<KernelServing>().Capabilities,
                () => storage.BindEventStarts(tenant), sp.GetService<TimeProvider>() ?? TimeProvider.System,
                sp.GetRequiredService<ILogger<KernelEventPublicationRelay>>(), storage.RetainsEventStartReceipts, storage.TakesOrderedEventScan,
                adoptExisting: storage.TakesInlineStarts && storage.TakesOrderedEventScan));
            services.AddSingleton<IKernelEventPublicationRegistration>(sp => sp.GetRequiredService<KernelEventPublicationRelay>());
        }
        services.AddSingleton(sp => new KernelShellRuntime(storage, sp.GetRequiredService<KernelServing>(),
            sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<ILoggerFactory>(),
            persistenceScope, tenant, retention, sp.GetService<TimeProvider>() ?? TimeProvider.System, protectChildExecutables, testTenant,
            sp.GetService<KernelEventPublicationRelay>(), PreparedStandaloneStarts, sp.GetService<KernelUserTaskRuntime>()));
        if (storage.TakesAuthoredStandaloneEvents)
            services.AddSingleton<IRuntimeAuthoredStandaloneEventAvailability, KernelStandaloneEventAvailability>();
        if (PreparedStandaloneStarts)
        {
            services.AddScoped<IRuntimePreparedStartAttemptProof>(sp => new KernelStandalonePreparedStartProof(persistenceScope, tenant,
                sp.GetRequiredService<KernelShellRuntime>().StandaloneStarts));
            services.AddScoped<IRuntimePreparedStandaloneRecipient>(sp => new KernelStandalonePreparedStartHandoff(
                sp.GetRequiredService<IServiceScopeFactory>(), persistenceScope, tenant,
                sp.GetRequiredService<KernelServing>().Capabilities, sp.GetRequiredService<KernelShellRuntime>().StandaloneStarts,
                PreparedStandaloneHttpFanOut || PreparedStandaloneHttpResponses ? sp.GetRequiredService<KernelServing>() : null,
                PreparedStandaloneHttpFanOut, PreparedStandaloneHttpResponses,
                storage.TakesPreparedHttpWaits ? new KernelStandaloneHttpWaits(sp.GetRequiredService<KernelServing>()) : null));
            if (PreparedStandaloneHttpResponses)
                services.AddScoped<IRuntimeStandaloneHttpResponseReader>(sp => new KernelStandaloneHttpResponseReader(persistenceScope, tenant,
                    sp.GetRequiredService<IRuntimeIngressDeliveryStore>(), sp.GetRequiredService<IRuntimePreparedStandaloneRecipient>(),
                    sp.GetRequiredService<KernelShellRuntime>().StandaloneStarts));
        }
        if (storage.TakesPreparedStarts)
            services.TryAddSingleton<KernelPublishedSourceCache>();
        if (storage.TakesPreparedStarts)
            services.Replace(ServiceDescriptor.Scoped<IWorkflowExecutionStartService>(sp =>
            {
                var runtime = sp.GetRequiredService<KernelShellRuntime>();
                var dispatcher = new KernelPublishedRunDispatcher(sp.GetRequiredService<IServiceScopeFactory>(),
                    sp.GetRequiredService<KernelServing>(), persistenceScope, runtime.StartPublishedAsync,
                    storage.TakesInlineStarts ? runtime.StartInlinePublishedAsync : null, storage.AtomicAdmission,
                    storage.AtomicFirstTurn ? runtime.StartDurableInlinePublishedAsync : null,
                    sourceCache: sp.GetRequiredService<KernelPublishedSourceCache>());
                return new WorkflowExecutionStartService(dispatcher, tenant.Tenant, sp.GetService<IHttpContextAccessor>(),
                    sp.GetService<NormalizedPrincipalValidator>());
            }));
        services.AddSingleton(sp => new KernelRuns(tenant, sp.GetRequiredService<KernelShellRuntime>().ReadAsync));
        if (testTenant is not null)
        {
            services.AddKeyedSingleton<IWorkflowTriggerBindingExtractor, WorkflowTriggerBindingExtractor>(
                IWorkflowDirectTestRunDispatcher.TriggerBindingKey);
            services.AddSingleton(sp => new KernelTestRuns(new(testTenant, sp.GetRequiredService<KernelShellRuntime>().ReadAsync)));
            services.AddScoped<IWorkflowDirectTestRunDispatcher>(sp => new KernelDirectTestRunDispatcher(
                sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<KernelServing>(), persistenceScope,
                sp.GetRequiredService<KernelShellRuntime>(), sp.GetRequiredService<KernelTestRuns>(),
                sp.GetRequiredService<KernelOperatorIngress>(), sp.GetRequiredService<TimeProvider>()));
            services.AddScoped<IWorkflowTestRunWaitControl>(sp => new KernelTestRunWaitControl(
                sp.GetRequiredService<KernelTestRuns>(), sp.GetRequiredService<KernelShellRuntime>(),
                sp.GetRequiredService<IServiceScopeFactory>(), persistenceScope, sp.GetRequiredService<TimeProvider>()));
        }
        services.AddSingleton(sp =>
        {
            var runtime = sp.GetRequiredService<KernelShellRuntime>();
            var http = RequireHttpSettings(sp);
            var shellPath = sp.GetRequiredService<ShellSettings>().GetConfigurationRoot()["WebRouting:Path"]?.Trim().Trim('/');
            var basePath = HttpBasePath(http);
            var requestBasePath = string.IsNullOrEmpty(shellPath) ? basePath : "/" + shellPath + basePath;
            return new KernelHttpRequestHandler(sp.GetRequiredService<KernelServing>(), runtime.IngressAsync,
                storage.ReadClockAsync, tenant, requestBasePath, http.SyncRequestTimeout, http.MaxRequestBodyBytes,
                enforceRequestTimeout: true);
        });
        KernelToolbox.Register(services);

        services.AddShellInitializer<PrepareKernelShell>(LifecyclePhase.Prepare, order: -100);
        // Before the EF modules migrate (order 0) and after the composition validators (-100 to -49): a kernel sharing the
        // Runtime store's database installs its store first.
        services.AddShellInitializer<InstallSharedKernelStore>(LifecyclePhase.Prepare, order: InstallSharedKernelStore.PrepareOrder);
        // Prepare-phase migrations make committed slots readable before the startup tasks reconcile new publications.
        services.AddShellInitializer<PrepareKernelPublications>(LifecyclePhase.Start, order: -1);
        // Start the owner after the task initializer has completed.
        services.AddShellInitializer<StartKernelShell>(LifecyclePhase.Start, order: 100);
        services.AddShellTerminator<StopKernelShell>(LifecyclePhase.Start, order: 100);
    }

    private sealed class ActivityOutputIntrinsicCapability : IRuntimeActivityConsumerCapability
    {
        public string ConsumerKey => WellKnownRuntimeActivityConsumers.Intrinsic;

        public IReadOnlyCollection<string> SupportedSchemaVersions { get; } = [WorkflowIntrinsicDescriptorSchemas.ActivityOutput];
    }

    private static TimeSpan? RetentionWindow(int? seconds, string setting) => seconds switch
    {
        null => null,
        >= 0 => TimeSpan.FromSeconds(seconds.Value),
        _ => throw new InvalidOperationException($"{setting} must be nonnegative.")
    };

    public void MapEndpoints(IEndpointRouteBuilder endpoints, IHostEnvironment? environment)
    {
        endpoints.MapGet("/runtime/workflows/retention", static async (HttpContext context, KernelRetentionActivation retention,
                KernelShellRuntime runtime, NormalizedPrincipalValidator principalValidator,
                IPermissionAuthorizationService authorization, CancellationToken token) =>
            {
                if (!principalValidator.TryGetNormalizedPrincipal(context.User, out var principal)) return Results.NotFound();
                var tenants = principal.FindAll(IdentityClaimTypes.TenantId).Take(2).Select(claim => claim.Value).ToArray();
                var tenant = tenants switch { [] => "default", [var single] => single, _ => null };
                if (!StringComparer.Ordinal.Equals(tenant, retention.Tenant)) return Results.NotFound();
                var permission = await authorization.AuthorizeAsync(
                    new PermissionEvaluationContext(principal, WorkflowRuntimePermissions.WorkflowRuntimeManage, retention.Tenant, context), token);
                if (!permission.Succeeded) return Results.NotFound();

                context.Response.Headers.CacheControl = "no-store";
                try { return Results.Ok(await runtime.ReadRetentionStatusAsync(token)); }
                catch (Exception error) when (error is StoreFormatException or DbException or TimeoutException)
                {
                    token.ThrowIfCancellationRequested();
                    return Results.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                        title: "The durable retention policy is unavailable.");
                }
            })
            .WithOwner(SelectedFeatureName)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .RequirePermission(WorkflowRuntimePermissions.WorkflowRuntimeManage)
            .WithName("GetKernelWorkflowRetention");

        var services = endpoints.ServiceProvider;
        var selection = services.GetRequiredService<KernelHttpEndpointSelection>();
        if (!selection.IsSelected(services)) return;

        var http = RequireHttpSettings(services);
        endpoints.Map(HttpBasePath(http) + "/{**path}", static (HttpContext context) =>
                context.RequestServices.GetRequiredService<KernelHttpRequestHandler>().HandleAsync(context))
            .WithOwner(SelectedFeatureName)
            .WithAuthoringModel(EndpointAuthoringModels.MinimalApi)
            .AllowPublic("kernel workflow HTTP endpoints", "Starts or resumes a published workflow on its configured HTTP route and returns its response.");
    }

    internal static WorkflowHttpEndpointSettings RequireHttpSettings(IServiceProvider services) =>
        services.GetService<WorkflowHttpEndpointSettings>() ?? throw new InvalidOperationException(
            "Kernel workflow HTTP endpoints require an Elsa.Activities.Http package that provides the shell's workflow HTTP settings.");

    internal static string HttpBasePath(WorkflowHttpEndpointSettings options)
    {
        var basePath = "/" + options.BasePath.Trim().Trim('/');
        if (basePath == "/" || basePath.IndexOfAny(['?', '#', '%', '{', '}']) >= 0)
            throw new InvalidOperationException("Kernel workflow HTTP endpoints require a dedicated decoded base path below the root.");
        if (options.MaxRequestBodyBytes <= 0 || options.MaxRequestBodyBytes == long.MaxValue)
            throw new InvalidOperationException("Kernel workflow HTTP endpoints require a positive request body limit below Int64.MaxValue.");
        return basePath;
    }
}

internal sealed record KernelHttpEndpointSelection(bool Required)
{
    public bool IsSelected(IServiceProvider services) =>
        Required || services.GetService<KernelWorkflowHttpActivities>() is not null;
}
