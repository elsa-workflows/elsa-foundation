using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Stores;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Commands;
using Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Stores;
using Elsa.Workflows.Design.Persistence.Core.Services;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Elsa.Tasks.Core;

namespace Elsa.Workflows.Design.Persistence.EntityFrameworkCore.DependencyInjection;

public static class WorkflowsDesignEntityFrameworkCoreRegistration
{
    private static readonly EfModuleBinding Binding = EfModuleBinding.For(typeof(WorkflowsDesignDbContext));

    public static IServiceCollection AddWorkflowsDesignEntityFrameworkCore(this IServiceCollection services, WorkflowsDesignEntityFrameworkCoreOptions options)
    {
        ArgumentNullException.ThrowIfNull(services); ArgumentNullException.ThrowIfNull(options);
        var addContext = Binding.Select<Action<IServiceCollection, WorkflowsDesignEntityFrameworkCoreOptions>>(
            options.Provider,
            AddContext<WorkflowsDesignSqliteDbContext>,
            AddContext<WorkflowsDesignSqlServerDbContext>,
            AddContext<WorkflowsDesignPostgreSqlDbContext>,
            AddContext<WorkflowsDesignMySqlDbContext>);
        var existingBackend = DesignPersistenceBackend.Find(services);
        if (existingBackend is not null)
        {
            if (existingBackend.Name != DesignPersistenceBackend.EntityFramework)
                throw new InvalidOperationException($"Workflow-design persistence backend '{existingBackend.Name}' is already selected; use an explicit replacement API to switch backends.");
            existingBackend.RemoveOwnedDescriptors(services);
        }
        else if (HasOwnedSurfaceRegistration(services))
            throw new InvalidOperationException("An explicit workflow-design persistence registration is already present; EF Core refuses to replace it implicitly.");
        // Persistence core is shared infrastructure, not an EF-owned descriptor. Register it
        // before capturing this backend so a later backend replacement cannot remove the default
        // access-context accessor (and a caller's TryAdd custom accessor still wins).
        services.AddPersistenceCore();
        services.TryAddSingleton<IServiceCollection>(services);
        // Publishing contributes this provider-neutral fallback before a persistence backend is selected.
        // It is replaceable, while any arbitrary layout registration remains an explicit composition error.
        foreach (var descriptor in services.Where(descriptor =>
                     descriptor.ServiceType == typeof(IWorkflowDefinitionVersionLayoutStore) && IsFallbackDescriptor(descriptor)).ToArray())
            services.Remove(descriptor);
        var registrationStart = services.Count;
        services.AddSingleton(options);
        addContext(services, options);
        services.TryAddScoped<IDesignAtomicWriter, EfDesignAtomicWriter>();
        if (options.WorkflowTemplatesEnabled)
            services.AddScoped<IWorkflowTemplateStore, EfWorkflowTemplateStore>();
        services.AddScoped<EfWorkflowLibraryStore>();
        services.AddScoped<IWorkflowLibraryStore>(provider => provider.GetRequiredService<EfWorkflowLibraryStore>());
        services.AddScoped<IWorkflowFolderDeletionStore>(provider => provider.GetRequiredService<EfWorkflowLibraryStore>());
        services.TryAddEnumerable(ServiceDescriptor.Scoped<Elsa.Workflows.Runtime.Core.Contracts.IWorkflowTriggerIndexObserver, WorkflowLibraryPublicationObserver>());
        services.TryAddScoped<IWorkflowDefinitionFactory, WorkflowDefinitionFactory>();
        services.TryAddScoped<IWorkflowDefinitionDraftFactory, WorkflowDefinitionDraftFactory>();
        services.TryAddScoped<IWorkflowDefinitionVersionFactory, WorkflowDefinitionVersionFactory>();
        services.TryAddScoped<IWorkflowDefinitionLookup, WorkflowDefinitionLookup>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<IStartupTask, ValidateDesignPersistenceReplacementContractsStartupTask>());
        services.AddScoped<WorkflowSourceRevisions>();
        services.AddScoped<EfWorkflowDefinitionStore>(); services.AddScoped<IWorkflowDefinitionStore>(sp => sp.GetRequiredService<EfWorkflowDefinitionStore>());
        services.AddScoped<EfWorkflowDefinitionVersionStore>(); services.AddScoped<IWorkflowDefinitionVersionStore>(sp => sp.GetRequiredService<EfWorkflowDefinitionVersionStore>());
        services.AddScoped<EfWorkflowDefinitionDraftStore>(); services.AddScoped<IWorkflowDefinitionDraftStore>(sp => sp.GetRequiredService<EfWorkflowDefinitionDraftStore>());
        services.AddScoped<EfWorkflowDefinitionVersionLayoutStore>(); services.AddScoped<IWorkflowDefinitionVersionLayoutStore>(sp => sp.GetRequiredService<EfWorkflowDefinitionVersionLayoutStore>());
        services.AddScoped<EfWorkflowDefinitionListProjectionStore>(); services.AddScoped<IWorkflowDefinitionListProjectionStore>(sp => sp.GetRequiredService<EfWorkflowDefinitionListProjectionStore>());
        services.AddScoped<IAddWorkflowDefinitionCommand, EfAddWorkflowDefinitionCommand>();
        services.AddScoped<IAddWorkflowDefinitionVersionCommand, EfAddWorkflowDefinitionVersionCommand>();
        services.AddScoped<ICreateDraftCommand, EfCreateDraftCommand>(); services.AddScoped<ICloneDraftFromVersionCommand, EfCloneDraftFromVersionCommand>();
        services.AddScoped<IDeleteWorkflowDefinitionPermanentlyCommand, EfDeleteWorkflowDefinitionPermanentlyCommand>(); services.AddScoped<IDeleteWorkflowDefinitionVersionCommand, EfDeleteWorkflowDefinitionVersionCommand>(); services.AddScoped<IDiscardDraftCommand, EfDiscardDraftCommand>();
        services.AddScoped<IMaterializeWorkflowDefinitionCommand, EfMaterializeWorkflowDefinitionCommand>(); services.AddScoped<IMaterializeWorkflowDefinitionVersionCommand, EfMaterializeWorkflowDefinitionVersionCommand>();
        services.AddScoped<IPromoteDraftToVersionCommand, EfPromoteDraftToVersionCommand>(); services.AddScoped<ISaveWorkflowDefinitionCommand, EfSaveWorkflowDefinitionCommand>(); services.AddScoped<ISubmitWorkflowDefinitionCommand, EfSubmitWorkflowDefinitionCommand>(); services.AddScoped<IUpdateDraftCommand, EfUpdateDraftCommand>();
        // Capture the exact descriptors emitted by this registration, including the provider's
        // closed DbContextOptions descriptor. Tracking by service type would leave stale provider
        // options behind when an application intentionally switches EF providers.
        var emitted = services.Skip(registrationStart).ToArray();
        DesignPersistenceBackend.Register(services, new DesignPersistenceBackend(
            DesignPersistenceBackend.EntityFramework,
            emitted
                // The provider-neutral startup validator survives backend replacement. The EF
                // observer is owned as an exact additive contribution and leaves with this backend.
                .Where(descriptor => descriptor.ServiceType != typeof(IStartupTask) &&
                    descriptor.ServiceType != typeof(IWorkflowTriggerIndexObserver))
                .ToArray(),
            emitted.Where(descriptor => descriptor.ServiceType == typeof(IWorkflowTriggerIndexObserver))));
        return services;
    }

    private static void AddContext<T>(IServiceCollection services, WorkflowsDesignEntityFrameworkCoreOptions options) where T : WorkflowsDesignDbContext
    {
        Binding.AddContext<T>(services, options.Pooling, (provider, builder) =>
        {
            Binding.Apply(builder, provider, options.Provider, options.ConnectionString, options.ConnectionName, options.Schema);
            // A pooled context's options are frozen before OnConfiguring runs, so the check is added here.
            builder.AddInterceptors(EfSchemaVersionMaterializationInterceptor.Instance);
        });
        services.AddScoped<WorkflowsDesignDbContext>(sp => sp.GetRequiredService<T>());
    }

    private static bool HasOwnedSurfaceRegistration(IServiceCollection services) => services.Any(descriptor =>
        OwnedServiceTypes.Contains(descriptor.ServiceType) &&
        descriptor.ServiceType != typeof(IDesignAtomicWriter) &&
        !IsFallbackDescriptor(descriptor));

    private static bool IsFallbackDescriptor(ServiceDescriptor descriptor) =>
        descriptor.ServiceType == typeof(IWorkflowDefinitionVersionLayoutStore) &&
        descriptor.ImplementationType is { } implementationType &&
        typeof(IDesignPersistenceFallback).IsAssignableFrom(implementationType);

    private static readonly Type[] OwnedServiceTypes =
    [
        typeof(WorkflowsDesignEntityFrameworkCoreOptions),
        typeof(WorkflowsDesignDbContext),
        typeof(DbContextOptions<WorkflowsDesignSqliteDbContext>),
        typeof(DbContextOptions<WorkflowsDesignSqlServerDbContext>),
        typeof(DbContextOptions<WorkflowsDesignPostgreSqlDbContext>),
        typeof(DbContextOptions<WorkflowsDesignMySqlDbContext>),
        typeof(WorkflowsDesignSqliteDbContext),
        typeof(WorkflowsDesignSqlServerDbContext),
        typeof(WorkflowsDesignPostgreSqlDbContext),
        typeof(WorkflowsDesignMySqlDbContext),
        typeof(IWorkflowTemplateStore),
        typeof(IWorkflowLibraryStore),
        typeof(IWorkflowFolderDeletionStore),
        typeof(EfWorkflowLibraryStore),
        typeof(IDesignAtomicWriter),
        typeof(IWorkflowDefinitionLookup),
        typeof(EfWorkflowDefinitionStore),
        typeof(EfWorkflowDefinitionVersionStore),
        typeof(EfWorkflowDefinitionDraftStore),
        typeof(EfWorkflowDefinitionVersionLayoutStore),
        typeof(EfWorkflowDefinitionListProjectionStore),
        typeof(IWorkflowDefinitionStore),
        typeof(IWorkflowDefinitionVersionStore),
        typeof(IWorkflowDefinitionDraftStore),
        typeof(IWorkflowDefinitionVersionLayoutStore),
        typeof(IWorkflowDefinitionListProjectionStore),
        typeof(IAddWorkflowDefinitionCommand),
        typeof(IAddWorkflowDefinitionVersionCommand),
        typeof(ICreateDraftCommand),
        typeof(ICloneDraftFromVersionCommand),
        typeof(IDeleteWorkflowDefinitionPermanentlyCommand),
        typeof(IDeleteWorkflowDefinitionVersionCommand),
        typeof(IDiscardDraftCommand),
        typeof(IMaterializeWorkflowDefinitionCommand),
        typeof(IMaterializeWorkflowDefinitionVersionCommand),
        typeof(IPromoteDraftToVersionCommand),
        typeof(ISaveWorkflowDefinitionCommand),
        typeof(ISubmitWorkflowDefinitionCommand),
        typeof(IUpdateDraftCommand)
    ];
}

public sealed class WorkflowsDesignEntityFrameworkCoreOptions
{
    public string Provider { get; set; } = "Sqlite";
    public string? ConnectionString { get; set; }
    public string? ConnectionName { get; set; }

    /// <summary>
    /// Optional database schema for this module's tables and its own migrations history table. Falls back to
    /// <see cref="EfSchema.ConfigurationKey"/>, then to the provider's own default. Ignored on SQLite and refused
    /// on MySQL, where a schema is a database.
    /// </summary>
    public string? Schema { get; set; }

    /// <summary>Reuse contexts from a pool instead of constructing one per scope.</summary>
    public bool Pooling { get; set; }
    public bool WorkflowTemplatesEnabled { get; set; } = true;
}
