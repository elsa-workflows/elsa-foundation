using Elsa.Actors.Hosting;
using System.ComponentModel;
using CShells.Features;
using CShells.Lifecycle;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Modularity.Core.Models;
using Elsa.Persistence.Core.Models;
using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Persistence.EntityFrameworkCore.HostMigration;
using Elsa.Workflows.Runtime.Extensions;
using Elsa.Workflows.Runtime.Services.Executables;
using Elsa.Workflows.Runtime.Services.Executions;
using Elsa.Workflows.Runtime.Services.Triggers;
using Elsa.Workflows.Runtime.Core.StandaloneTriggers;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Engine.Serving.ActivationStrategies;
using Elsa.Workflows.Engine.Durable;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Core.WorkloadClasses;
using Elsa.Workflows.Engine.Hosting.WorkloadClasses;
using Elsa.Workflows.Engine.Model;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Elsa.Workflows.Engine.Hosting;

/// <summary>Activates the workflow engine to serve published workflows in-process.</summary>
[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Workflows")]
[ManifestFeatureCategory("Runtime")]
[ShellFeature(
    name: FeatureName,
    DisplayName = "Workflow Engine Hosting",
    Description = "Hosts published workflows in-process on the workflow engine.",
    DependsOn = new object[] { WorkflowsEngineFeature.FeatureName, "Tasks" })]
[UsesEfModule(EngineEfModule.ModuleName)]
public class WorkflowsEngineHostingFeature : IShellFeature, IPostConfigureShellServices
{
    public const string FeatureName = "WorkflowsEngineHosting";

    internal virtual string SelectedFeatureName => FeatureName;
    internal virtual bool AllowsRequestEndpoints => false;

    [ManifestSetting(DisplayName = "Provider", Description = "Use SQLite, PostgreSQL, SqlServer, MySQL, or the name of a store provider that another feature registers.", Category = "Persistence", DefaultValue = "SQLite")]
    public string Provider { get; set; } = "SQLite";

    [ManifestSetting(DisplayName = "SQLite file", Description = "Path to a dedicated local SQLite engine database. Relative paths are resolved against the process working directory, and the parent directory must already exist.", Category = "Persistence")]
    public string? SqlitePath { get; set; }

    [ManifestSetting(DisplayName = "Connection string",
        Description = "Connection string to the engine database on PostgreSQL, SQL Server or MySQL. Leave empty to share the Runtime store's connection, which lets published starts commit atomically.",
        Category = "Persistence", Secret = true)]
    public string? ConnectionString { get; set; }

    /// <summary>Unset: on when Runtime and the engine share one connection string on a store that supports it (every one but SQLite).
    /// True refuses startup otherwise.</summary>
    [ManifestSetting(DisplayName = "Atomic admission",
        Description = "Commit executable protection and a published start together. Unset turns it on when Runtime and the engine share one connection string on a database server; false turns it off.",
        Category = "Persistence")]
    public bool? AtomicAdmission { get; set; }

    /// <summary>Unset: follows <see cref="AtomicAdmission"/>. True requires it.</summary>
    [ManifestSetting(DisplayName = "Atomic first turn",
        Description = "Run the first turn of an eligible published Balanced workflow on a local owner and commit it together with executable protection. Unset follows atomic admission.",
        Category = "Persistence")]
    public bool? AtomicFirstTurn { get; set; }

    /// <summary>One to eight. Unset: four with the atomic first turn, else one. More than one requires the atomic first turn.</summary>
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

    [ManifestSetting(DisplayName = "Jobs per host",
        Description = "How many background jobs this host runs at once.",
        Category = "Performance", DefaultValue = "64")]
    public int JobsPerHost { get; set; } = 64;

    [ManifestSetting(DisplayName = "Jobs per workflow",
        Description = "How many background jobs of one workflow run at once, over all hosts.",
        Category = "Performance", DefaultValue = "2")]
    public int JobsPerWorkflow { get; set; } = 2;

    [ManifestSetting(DisplayName = "Tenant requests per second",
        Description = "How many workflow starts this host accepts from one tenant per second, and at once after a quiet second. The same number applies separately to messages and events for workflows. The host answers 429 beyond it. Every further host adds its own number.",
        Category = "Performance", DefaultValue = "1000")]
    public int TenantRequestsPerSecond { get; set; } = 1000;

    /// <summary>Unset: the default pool alone, which every job is in that gets no pool from <see cref="Jobs"/> or <see cref="WorkloadClasses"/>.</summary>
    [ManifestSetting(DisplayName = "Job pools",
        Description = "The worker pools that this host is in. It runs the background jobs of these pools and no others. Unset puts it in the pool 'default', where every job goes that has no Pool under Jobs and no JobPool from its workload class.",
        Category = "Runtime")]
    public string[]? JobPools { get; set; }

    /// <summary>Unset: the module that declares a job decides. One turns retries off.</summary>
    [ManifestSetting(DisplayName = "Job attempts",
        Description = "How often any background job runs at most when it reports a failure that is safe to retry. Unset leaves the number to each job; 1 turns retries off.",
        Category = "Runtime")]
    public int? JobAttempts { get; set; }

    /// <summary>A stopping host that gives a job back counts too, so a low limit also ends long jobs that several deployments interrupt.</summary>
    [ManifestSetting(DisplayName = "Lost job attempts",
        Description = "How many attempts of a background job may be lost, because the host died or stopped, before the job fails instead of running again. It keeps a job that ends its host every time from taking down one host after another.",
        Category = "Runtime", DefaultValue = "10")]
    public int LostJobAttempts { get; set; } = 10;

    /// <summary>The settings of single jobs, by the name of the job. A background activity's job has the name of its activity type.</summary>
    [ManifestSetting(DisplayName = "Jobs",
        Description = "Settings of single background jobs, by job name or activity type: MaxAttempts, FirstDelay and Pool. They cannot turn retries on for a job whose module leaves them off.",
        Category = "Runtime")]
    public IDictionary<string, JobSettings>? Jobs { get; set; }

    /// <summary>Unset: all work is ordinary work.</summary>
    [ManifestSetting(DisplayName = "Workload classes",
        Description = "Kinds of work, by name, that get their own part of the engine so that other workflows don't wait behind them: Number, Workers, Workflows, Sources and JobPool. Every host needs the same classes. Needs a database server.",
        Category = "Performance")]
    public IDictionary<string, WorkloadClassSettings>? WorkloadClasses { get; set; }

    [ManifestSetting(DisplayName = "Tenant", Description = "The tenant bound to this shell's engine ingress and reads.", Category = "Runtime", DefaultValue = "default")]
    public string Tenant { get; set; } = "default";

    [ManifestSetting(DisplayName = "Standalone trigger handoff",
        Description = "Bind standalone Event, HTTP, Timer and Cron sources to this shell with prepared Runtime persistence.",
        Category = "Runtime")]
    public bool PreparedStandaloneStarts { get; set; }

    /// <summary>Private opt-in for qualifying standalone asynchronous HTTP fan-out.</summary>
    internal bool PreparedStandaloneRequestFanOut { get; set; }

    /// <summary>Private opt-in for qualifying responses to standalone HTTP sources.</summary>
    internal bool PreparedStandaloneRequestResponses { get; set; }

    [ManifestSetting(DisplayName = "Finished retention (seconds)", Description = "Minimum age for automatic deletion of finished runs. Leave empty to keep them.", Category = "Retention")]
    public int? FinishedRetentionSeconds { get; set; }

    [ManifestSetting(DisplayName = "Cancelled retention (seconds)", Description = "Minimum age for automatic deletion of cancelled runs. Leave empty to keep them.", Category = "Retention")]
    public int? CancelledRetentionSeconds { get; set; }

    [ManifestSetting(DisplayName = "Faulted retention (seconds)", Description = "Minimum age for automatic deletion of resolved faults. Leave empty to keep them.", Category = "Retention")]
    public int? FaultedRetentionSeconds { get; set; }

    [ManifestSetting(DisplayName = "Retention confirmation", Description = "Receipt from the retention policy preview for this tenant and store.", Category = "Retention")]
    public string? RetentionConfirmation { get; set; }

    /// <summary>
    /// Whether runs may record the inputs and outputs of their steps and the changes of their workflow variables. A test run
    /// then records them, and a published workflow does when its author asks for it.
    /// </summary>
    [ManifestSetting(DisplayName = "Record run values",
        Description = "Let test runs, and published workflows that ask for it, record step inputs, step outputs and variable changes.",
        Category = "Run values", DefaultValue = "true")]
    public bool RecordValues { get; set; } = true;

    [ManifestSetting(DisplayName = "Recorded values per turn (bytes)",
        Description = "The most value bytes one turn of a run records. A value that does not fit is listed without its content. At most 16777216.",
        Category = "Run values", DefaultValue = "8388608")]
    public int RecordedValueTurnBytes { get; set; } = 8 * 1024 * 1024;

    [ManifestSetting(DisplayName = "Recorded values per run (bytes)",
        Description = "The most value bytes one run records over all its turns. A value that does not fit is listed without its content. At most 1073741824.",
        Category = "Run values", DefaultValue = "268435456")]
    public int RecordedValueRunBytes { get; set; } = 256 * 1024 * 1024;

    [ManifestSetting(DisplayName = "Recorded value retention (days)",
        Description = "How long the recorded values of published workflows are kept. A workflow can choose a shorter period.",
        Category = "Retention", DefaultValue = "30")]
    public int RecordedValueRetentionDays { get; set; } = 30;

    // Deleting a run removes its values in one commit, which has to end within the owner's lease.
    private const int MaximumRecordedValueRunBytes = 1024 * 1024 * 1024;
    private const int MaximumRecordedValueRetentionDays = 3650;

    public virtual void ConfigureServices(IServiceCollection services)
    {
        if (TenantRequestsPerSecond < 1)
            throw new InvalidOperationException("Set TenantRequestsPerSecond to 1 or more.");
        var publisherScope = PreparedStandaloneStarts ? EmbeddedActorTenant.Bind(Tenant) : null;
        var storage = EngineShellStorage.Create(Provider, SqlitePath, ConnectionString, TenantRequestsPerSecond, publisherScope,
            WorkloadClasses is { Count: > 0 } ? new(WorkloadClasses, EmbeddedActorTenant.Bind(Tenant).Tenant) : null);
        PreparedStandaloneRequestFanOut = storage.ServesStandaloneSources;
        PreparedStandaloneRequestResponses = storage.ServesStandaloneSources;
        if (storage.IsSelected) ConfigureStoreSettings(storage);
        ConfigureServices(services, storage);
        services.TryAddScoped<IWorkflowExecutionPartitionAccessor, PersistenceWorkflowExecutionPartitionAccessor>();
        services.TryAddSingleton<IWorkflowExecutableInputValidator, WorkflowExecutableInputValidator>();
        services.TryAddSingleton<IRuntimeExecutionIdGenerator, RuntimeExecutionIdGenerator>();
        services.AddWorkflowTestRunTransport();
        ConfigureStartDispatcher(services);
    }

    private void ConfigureStoreSettings(EngineShellStorage storage)
    {
        // The settings that contradict each other or the store are refused here; the rest is decided at start, once the engine
        // knows whether it shares the Runtime store's connection (EngineShellStorage.ResolveAtomicModeAsync).
        if (AtomicAdmission == true && !storage.SupportsAtomicAdmission)
            throw new InvalidOperationException("Atomic admission requires an engine store that supports it, such as a database server.");
        if (AtomicFirstTurn == true && (AtomicAdmission == false || !storage.SupportsAtomicAdmission))
            throw new InvalidOperationException(storage.SupportsAtomicAdmission
                ? "The atomic first turn requires atomic admission."
                : "The atomic first turn requires atomic admission, which requires an engine store that supports it, such as a database server.");
        if (AtomicFirstTurnOwners is < 1 or > 8 ||
            AtomicFirstTurnOwners > 1 && (AtomicFirstTurn == false || AtomicAdmission == false || !storage.SupportsAtomicAdmission))
            throw new InvalidOperationException("One to eight local owners can be selected, and more than one only with the atomic first turn.");
        storage.AtomicAdmissionSetting = AtomicAdmission;
        storage.AtomicFirstTurnSetting = AtomicFirstTurn;
        storage.AtomicFirstTurnOwnersSetting = AtomicFirstTurnOwners;
        storage.AtomicGroupCommit = AtomicGroupCommit ?? true;
        storage.AtomicGroupCommitInFlight = AtomicGroupCommitInFlight ?? InlineRootRequests.DefaultGroupCommitInFlight;
    }

    public void PostConfigureServices(IServiceCollection services)
    {
        // Every feature has registered its services now, so a store provider that another feature brings can be selected.
        if (services.LastOrDefault(descriptor => descriptor.ServiceType == typeof(EngineShellStorage) && !descriptor.IsKeyedService)?
                .ImplementationInstance is EngineShellStorage storage)
        {
            var late = !storage.IsSelected;
            storage.SelectRegistered(Provider, services);
            if (late)
            {
                ConfigureStoreSettings(storage);
                AddStoreServices(services, storage);
            }
        }
        services.TryAddSingleton<IWorkflowExecutableStartPolicy, AllowWorkflowExecutableStartPolicy>();
        if (WorkloadClasses is { Count: > 0 }) services.TryAddSingleton<IWorkloadClassifier>(new ConfiguredWorkloadClassifier(WorkloadClasses));
        // IRuntimeSecretMask is a replacement contract: this host registers its default with TryAdd, so a host that composes
        // its own first keeps it, and a second registration fails startup here, naming each, instead of the last one winning.
        var masks = ImplementationsOf(services, typeof(IRuntimeSecretMask));
        if (masks.Length > 1)
            throw new Elsa.Workflows.Runtime.Core.Exceptions.MultipleRuntimeSecretMasksException(masks);
        if (ImplementationsOf(services, typeof(IJobDispatcher)) is { Length: > 1 } dispatchers)
            throw new InvalidOperationException($"A host can leave its background jobs to one scheduler, but several are registered: {string.Join(", ", dispatchers)}.");
        if (ImplementationsOf(services, typeof(IWorkloadClassifier)) is { Length: > 1 } classifiers)
            throw new InvalidOperationException($"A host has one workload classifier, but several are registered: {string.Join(", ", classifiers)}.");
    }

    private static string[] ImplementationsOf(IServiceCollection services, Type contract) => services
        .Where(descriptor => descriptor.ServiceType == contract && !descriptor.IsKeyedService)
        .Select(descriptor => descriptor.ImplementationType?.FullName is { } implementation ? $"'{implementation}'"
            : descriptor.ImplementationInstance?.GetType().FullName is { } instance ? $"an instance of '{instance}'"
            : "a factory registration")
        .ToArray();

    internal void ConfigureServices(IServiceCollection services, EngineShellStorage storage)
    {
        if ((PreparedStandaloneRequestFanOut || PreparedStandaloneRequestResponses) && !PreparedStandaloneStarts)
            throw new InvalidOperationException("Protected standalone HTTP requires the source-owned standalone handoff.");
        if (services.Any(descriptor => !descriptor.IsKeyedService && descriptor.ServiceType == typeof(EngineShellStorage)))
            throw new InvalidOperationException("The shell must select one Engine hosting feature.");
        var tenant = EmbeddedActorTenant.Bind(Tenant);
        var testTenant = EmbeddedActorTenant.Isolate(tenant, "workflow-test-run");
        var persistenceScope = new PersistenceScope(tenant.Tenant);
        var proposedRetention = new ActorRetentionWindows(RetentionWindow(FinishedRetentionSeconds, nameof(FinishedRetentionSeconds)),
            RetentionWindow(CancelledRetentionSeconds, nameof(CancelledRetentionSeconds)),
            RetentionWindow(FaultedRetentionSeconds, nameof(FaultedRetentionSeconds)));
        var retention = new EngineRetentionActivation(tenant, proposedRetention, RetentionConfirmation);
        var valueRecording = ValueRecordingLimits();
        if (JobsPerHost < 1 || JobsPerWorkflow < 1)
            throw new InvalidOperationException("Set JobsPerHost and JobsPerWorkflow to 1 or more.");
        if (LostJobAttempts < 1)
            throw new InvalidOperationException("Set LostJobAttempts to 1 or more.");
        if (JobAttempts < 1 || Jobs?.Values.Any(job => job.MaxAttempts < 1 || job.FirstDelay < TimeSpan.Zero) == true)
            throw new InvalidOperationException("Set JobAttempts, and MaxAttempts under Jobs, to 1 or more, and FirstDelay to zero or longer.");
        var pools = JobPools ?? [JobPool.Default];
        var classPools = (WorkloadClasses?.Values ?? []).Where(settings => settings.JobPool is not null)
            .ToDictionary(settings => settings.Number, settings => settings.JobPool!.ToLowerInvariant());
        if (pools.Length == 0 || !pools.Concat(Jobs?.Values.Select(job => job.Pool).OfType<string>() ?? []).Concat(classPools.Values).All(JobPool.IsName))
            throw new InvalidOperationException("Name at least one pool in JobPools, or leave it out. A pool name there, in Pool under Jobs, and in " +
                "JobPool under WorkloadClasses has 1 to 64 letters, digits, dashes and underscores.");
        var jobs = new EngineJobSettings(JobsPerHost, JobsPerWorkflow, JobAttempts, LostJobAttempts, new Dictionary<string, JobSettings>(Jobs ?? new Dictionary<string, JobSettings>(), StringComparer.OrdinalIgnoreCase),
            [.. pools.Select(pool => pool.ToLowerInvariant()).Distinct()], classPools);
        services.AddSingleton(jobs);
        services.AddSingleton<EngineJobs>();
        services.AddSingleton(storage);
        services.AddSingleton(persistenceScope);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRuntimeActivityConsumerCapability, IntrinsicCapability>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRuntimeActivityConsumerCapability, RegisteredActivityCapability>());
        services.AddSingleton(new EngineOperatorIngress(storage.OpenOperatorsAsync, storage.ReadClockAsync, storage.CanRecoverAsync));
        services.TryAddSingleton<Elsa.Activities.ActivityKeyRegistry>();
        services.TryAddSingleton<Elsa.Activities.IWorkflowEvents>(sp =>
            new EngineWorkflowEvents(sp.GetRequiredService<EngineShellRuntime>(), tenant, sp.GetRequiredService<Elsa.Activities.ActivityKeyRegistry>(),
                sp.GetRequiredService<EngineServing>(), sp.GetRequiredService<WorkflowActivationStrategies>()));
        services.TryAddSingleton<Elsa.Activities.IRecurringEvents, EngineRecurringEvents>();
        services.TryAddSingleton<Elsa.Activities.IWorkflowWaits>(sp =>
            new EngineWorkflowWaits(sp.GetRequiredService<EngineShellRuntime>(), tenant));
        // The mapper binds the registered factory. The invoker admits it within this activation's service scope.
        services.AddSingleton(new RegisteredLeafInvocation());
        // #6396: an installed activity with a connection input resolves the connection through a service that registers the
        // revealed credentials with the mask, under the activity's invocation; RegisteredLeafInvocation masks fault text with it.
        // Scoped, so it holds only the values of the run whose scope it belongs to.
        services.TryAddScoped<IRuntimeSecretMask, Elsa.Workflows.Runtime.Services.Values.DefaultRuntimeSecretMask>();
        // #6396: the installed-activity runner closes it for a run of another tenant; connection applicators read it. A direct
        // Test Run of this shell belongs to its tenant and keeps it open (spec 1261).
        services.TryAddScoped<WorkflowConnectionAdmission>();
        services.TryAddKeyedScoped<Func<WorkflowConnectionAdmission, string?>>(typeof(WorkflowConnectionAdmission), (provider, _) =>
        {
            var admission = provider.GetRequiredService<WorkflowConnectionAdmission>();
            return current => ReferenceEquals(current, admission) ? admission.InvocationId : null;
        });
        services.AddSingleton(retention);
        services.AddSingleton(sp =>
        {
            var scopes = sp.GetRequiredService<IServiceScopeFactory>();
            var logger = sp.GetRequiredService<ILogger<PortableNativeExpressions>>();
            return new PortableNativeExpressions(() =>
            {
                var scope = scopes.CreateAsyncScope();
                return (scope.ServiceProvider, scope);
            }, new LoggedExecutionWarnings(logger));
        });
        services.AddSingleton(new WorkflowScheduleCutoverClock(persistenceScope, storage.ReadClockAsync));
        services.AddSingleton(sp =>
        {
            var recurrenceIndexes = sp.GetKeyedServices<Elsa.Activities.ITriggerIndex>(Elsa.Activities.TriggerReach.Recurrence).ToArray();
            var servesSchedules = recurrenceIndexes.Length != 0 || sp.GetService<EngineWorkflowScheduleActivities>() is not null;
            return new EngineServing(capabilities: new EngineHostCapabilities(Schedules: servesSchedules, Timers: true,
                    Children: true, SelfSends: true, RequestWaits: true)
                {
                    RequestEndpoints = ServesRequestEndpoints(sp),
                    HasStorageDriver = sp.GetRequiredService<IRuntimeDurableValueStorageDriverRegistry>().Contains,
                    SupportsExpressionLanguage = sp.GetRequiredService<PortableNativeExpressions>().SupportsLanguage
                },
                publicationScope: persistenceScope, requestIndexes: sp.GetKeyedServices<Elsa.Activities.ITriggerIndex>(
                    Elsa.Activities.TriggerReach.Request).ToArray(),
                recurrenceIndexes: recurrenceIndexes)
            {
                ProtectsRequestStarts = true,
                PrepareExpressionAdmission = sp.GetRequiredService<PortableNativeExpressions>().LoadLanguagesAsync
            };
        });
        if (storage.IsSelected) AddStoreServices(services, storage);
        services.TryAddSingleton(sp => new RuntimeTriggerCapabilities(true)
        {
            ServedRequestStarts = ServesRequestEndpoints(sp),
            ServedRequestWaits = ServesRequestEndpoints(sp)
        });
        services.AddSingleton(sp => new EngineEventPublicationRelay(sp.GetRequiredService<IServiceScopeFactory>(),
            new(persistenceScope, tenant.Tenant), tenant, sp.GetRequiredService<EngineServing>().Capabilities,
            sp.GetRequiredService<WorkflowActivationStrategies>(), () => storage.BindEventStarts(tenant), sp.GetService<TimeProvider>() ?? TimeProvider.System,
            sp.GetRequiredService<ILogger<EngineEventPublicationRelay>>()));
        services.AddSingleton<IEngineEventPublicationRegistration>(sp => sp.GetRequiredService<EngineEventPublicationRelay>());
        services.AddEfMigrateOptions();
        services.AddSingleton(sp =>
        {
            storage.MigrateOptions = sp.GetRequiredService<IOptions<EfMigrateOptions>>().Value;
            storage.Workloads?.Use(sp.GetRequiredService<IWorkloadClassifier>(), sp.GetRequiredService<EngineServing>().Registry,
                sp.GetRequiredService<ILogger<WorkloadPlacement>>());
            // The runtime looks for the dispatcher when it starts, because a dispatcher may use IJobRunner, which needs the runtime.
            return new EngineShellRuntime(storage, sp.GetRequiredService<EngineServing>(), sp.GetRequiredService<PortableNativeExpressions>(),
            sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<ILoggerFactory>(),
            persistenceScope, tenant, retention, sp.GetService<TimeProvider>() ?? TimeProvider.System, testTenant, sp.GetRequiredService<EngineJobs>(),
            JobStopGrace(sp.GetRequiredService<IOptions<HostOptions>>().Value.ShutdownTimeout), sp.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? default,
            sp.GetRequiredService<IRuntimeDurableValueStorageDriverRegistry>(), sp.GetService<IJobDispatcher>,
            sp.GetRequiredService<StuckEngine>().End, sp.GetService<EngineEventPublicationRelay>(), PreparedStandaloneStarts, valueRecording);
        });
        services.AddSingleton<StuckEngine>();
        services.AddSingleton<IJobRunner, EngineJobRunner>();
        if (storage.ServesStandaloneSources)
            services.AddSingleton<IRuntimeAuthoredStandaloneEventAvailability, EngineStandaloneEventAvailability>();
        if (PreparedStandaloneStarts)
        {
            services.AddScoped<IRuntimePreparedStartAttemptProof>(sp => new EngineStandalonePreparedStartProof(persistenceScope, tenant,
                sp.GetRequiredService<EngineShellRuntime>().StandaloneStarts));
            services.AddScoped<IRuntimePreparedStandaloneRecipient>(sp => new EngineStandalonePreparedStartHandoff(
                sp.GetRequiredService<IServiceScopeFactory>(), persistenceScope, tenant,
                sp.GetRequiredService<EngineServing>().Capabilities, sp.GetRequiredService<EngineShellRuntime>().StandaloneStarts,
                sp.GetService<IRuntimePreparedRequestAdapter>(),
                PreparedStandaloneRequestFanOut, PreparedStandaloneRequestResponses,
                storage.ServesStandaloneSources));
            if (PreparedStandaloneRequestResponses)
                services.AddScoped<IRuntimeStandaloneResponseReader>(sp => sp.GetService<IRuntimePreparedRequestAdapter>() is { } requests
                    ? new EngineStandaloneRequestResponseReader(persistenceScope, tenant,
                        sp.GetRequiredService<IRuntimeIngressDeliveryStore>(), sp.GetRequiredService<IRuntimePreparedStandaloneRecipient>(),
                        sp.GetRequiredService<EngineShellRuntime>().StandaloneStarts, requests)
                    : null!);
        }
        services.TryAddSingleton<EnginePublishedSourceCache>();
        services.AddScoped(sp =>
        {
            var runtime = sp.GetRequiredService<EngineShellRuntime>();
            return new EnginePublishedRunDispatcher(sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<EngineServing>(), persistenceScope, runtime.StartPublishedAsync,
                runtime.StartInlinePublishedAsync, storage.AtomicAdmission,
                storage.AtomicFirstTurn ? runtime.StartDurableInlinePublishedAsync : null,
                sourceCache: sp.GetRequiredService<EnginePublishedSourceCache>());
        });
        services.AddSingleton(sp => new EngineRuns(tenant, sp.GetRequiredService<EngineShellRuntime>().ReadAsync));
        services.AddScoped<IUnfinishedWorkflowRunReader, EngineUnfinishedWorkflowRunReader>();
        services.AddKeyedSingleton<IWorkflowTriggerBindingExtractor, WorkflowTriggerBindingExtractor>(
            IWorkflowDirectTestRunDispatcher.TriggerBindingKey);
        services.AddSingleton(sp => new EngineTestRuns(new(testTenant, sp.GetRequiredService<EngineShellRuntime>().ReadAsync)));
        services.AddScoped<IWorkflowDirectTestRunDispatcher>(sp => new EngineDirectTestRunDispatcher(
            sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<EngineServing>(), persistenceScope,
            sp.GetRequiredService<EngineShellRuntime>(), sp.GetRequiredService<EngineTestRuns>(),
            sp.GetRequiredService<EngineOperatorIngress>(), sp.GetRequiredService<TimeProvider>(),
            sp.GetServices<Elsa.Activities.ITriggerIndex>().ToArray()));
        services.AddScoped<IWorkflowTestRunWaitControl>(sp => new EngineTestRunWaitControl(
            sp.GetRequiredService<EngineTestRuns>(), sp.GetRequiredService<EngineShellRuntime>(),
            sp.GetRequiredService<IServiceScopeFactory>(), persistenceScope, sp.GetRequiredService<TimeProvider>()));
        ConfigureHostServices(services, storage, tenant);

        services.AddShellInitializer<PrepareEngineShell>(LifecyclePhase.Prepare, order: -100);
        services.AddShellInitializer<PrepareEngineStore>(LifecyclePhase.Prepare, order: 0);
        services.AddTransient<IElsaStoreMigration, PrepareEngineStore>();
        // Prepare-phase migrations make committed slots readable before the startup tasks reconcile new publications.
        services.AddShellInitializer<PrepareEnginePublications>(LifecyclePhase.Start, order: -1);
        // Start the owner after the task initializer has completed.
        services.AddShellInitializer<StartEngineShell>(LifecyclePhase.Start, order: 100);
        services.AddShellTerminator<StopEngineShell>(LifecyclePhase.Start, order: 100);
    }

    private void AddStoreServices(IServiceCollection services, EngineShellStorage storage)
    {
        if (storage.CanSharePublicationState)
            services.AddScoped<IWorkflowActivationRouteGuard, EnginePeerRouteGuard>();
        else
            // A reload runs the new engine beside the old one for a while, as two hosts would.
            services.AddSingleton(new ShellRestartRequirement(SelectedFeatureName));
    }

    internal virtual void ConfigureHostServices(IServiceCollection services, EngineShellStorage storage, BoundScope tenant)
    {
    }

    internal virtual void ConfigureStartDispatcher(IServiceCollection services)
    {
        if (services.Any(descriptor => descriptor.ServiceType == typeof(EnginePublishedRunDispatcher)))
            services.TryAddScoped<IWorkflowStartDispatcher>(provider => provider.GetRequiredService<EnginePublishedRunDispatcher>());
    }

    // The intrinsic descriptors this host takes. The initial schema is every intrinsic's own, in a workflow and in a
    // reusable activity's body (Set, Correlate and Set Name there, spec 1244); the activity-output schema is a body's Set
    // Output of a declared output. Which kinds run is the mapper's to say: it refuses Merge, Reduce, Return and Control
    // with the node named (NativeExecutableMapper.TypeOf).
    private sealed class IntrinsicCapability : IRuntimeActivityConsumerCapability
    {
        public string ConsumerKey => WellKnownRuntimeActivityConsumers.Intrinsic;

        public IReadOnlyCollection<string> SupportedSchemaVersions { get; } = [RuntimeActivityDescriptor.InitialSchemaVersion, WorkflowIntrinsicDescriptorSchemas.ActivityOutput];
    }

    // The engine runs every activity a module registered; which ones are installed is the registry's to say.
    private sealed class RegisteredActivityCapability : IRuntimeActivityConsumerCapability
    {
        public string ConsumerKey => Elsa.Activities.ActivityRegistry.CatalogConsumer;

        public IReadOnlyCollection<string> SupportedSchemaVersions { get; } = [RuntimeActivityDescriptor.InitialSchemaVersion];
    }

    private ValueRecordingLimits? ValueRecordingLimits()
    {
        if (RecordedValueTurnBytes is <= 0 or > ActorValueRecord.MaximumTurnBytes)
            throw new InvalidOperationException($"{nameof(RecordedValueTurnBytes)} must be between 1 and {ActorValueRecord.MaximumTurnBytes}.");
        if (RecordedValueRunBytes is <= 0 or > MaximumRecordedValueRunBytes)
            throw new InvalidOperationException($"{nameof(RecordedValueRunBytes)} must be between 1 and {MaximumRecordedValueRunBytes}.");
        if (RecordedValueRetentionDays is <= 0 or > MaximumRecordedValueRetentionDays)
            throw new InvalidOperationException($"{nameof(RecordedValueRetentionDays)} must be between 1 and {MaximumRecordedValueRetentionDays}.");
        return RecordValues ? new(RecordedValueTurnBytes, RecordedValueRunBytes, RecordedValueRetentionDays) : null;
    }

    private static TimeSpan? RetentionWindow(int? seconds, string setting) => seconds switch
    {
        null => null,
        >= 0 => TimeSpan.FromSeconds(seconds.Value),
        _ => throw new InvalidOperationException($"{setting} must be nonnegative.")
    };
    private bool ServesRequestEndpoints(IServiceProvider services) =>
        AllowsRequestEndpoints && services.GetRequiredService<IServiceProviderIsService>()
            .IsService(typeof(IRuntimePreparedRequestAdapter));

    // A third for requests that wait for an answer, a third for jobs, and the rest to save and hand over the workflows.
    private static TimeSpan JobStopGrace(TimeSpan shutdownTimeout) =>
        shutdownTimeout == Timeout.InfiniteTimeSpan ? shutdownTimeout : shutdownTimeout / 3;
}
