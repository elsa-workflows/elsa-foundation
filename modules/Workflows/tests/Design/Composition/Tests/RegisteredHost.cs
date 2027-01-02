using Elsa.Activities;
using Elsa.Activities.ControlFlow;
using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Core.Models;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Persistence.Core.Services;
using Elsa.Activities.Design.Reconciliation.Clr;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Elsa.Activities.DispatchWorkflow.Runtime.Activities;
using Elsa.Activities.Primitives.Activities;
using Elsa.Activities.Scheduling.Activities;
using Elsa.Activities.Sequence;
using Elsa.Primitives.Contracts;
using Elsa.Serialization.Core;
using Elsa.Serialization.SystemText;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Services;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Validations.Core.Events;
using Elsa.Workflows.Design.Validations.Core.Models;
using Elsa.Workflows.Design.Validations.Handlers;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Workflows.Design.Composition.Tests;

/// <summary>Use Elsa's registered activities, CLR reconciliation, version factory and validation pipeline. Only storage is in memory.</summary>
internal sealed class RegisteredHost : IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly IServiceScope _scope;
    private readonly VersionStore _store = new();
    public IServiceProvider Services => _scope.ServiceProvider;
    public IActivityComposition Inspector => Services.GetRequiredService<IActivityComposition>();

    public RegisteredHost(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        new SerializationFeature().ConfigureServices(services);
        new ClrActivityReconciliationFeature().ConfigureServices(services);
        new ActivitiesSequenceFeature().ConfigureServices(services);
        new ActivitiesControlFlowFeature().ConfigureServices(services);
        services.AddActivity<Delay>().AddActivity<WriteLine>().AddActivity<DispatchWorkflow>();
        services.AddSingleton<IActivityDefinitionLookup>(_store);
        services.AddSingleton<IActivityDefinitionHasher, DefaultActivityDefinitionHasher>();
        services.AddSingleton<IIdentityGenerator, UnusedIdentity>();
        services.AddScoped<IActivityDefinitionFactory, ActivityDefinitionFactory>();
        services.AddScoped<IActivityDefinitionVersionFactory, ActivityDefinitionVersionFactory>();
        services.AddScoped<IActivityStructureService, DefaultActivityStructureService>();
        services.AddScoped<ExecuteValidations>();
        configure(services);
        _provider = services.BuildServiceProvider(validateScopes: true);
        _scope = _provider.CreateScope();
    }

    public async Task ReconcileAsync()
    {
        var source = Services.GetRequiredService<ClrActivityReconciliationSource>();
        var definitions = Services.GetRequiredService<IActivityDefinitionFactory>();
        var versions = Services.GetRequiredService<IActivityDefinitionVersionFactory>();
        var serializer = Services.GetRequiredService<IPayloadSerializer>();
        foreach (var entry in await source.Read(CancellationToken.None))
        {
            var definition = definitions.Create(entry.ActivityTypeKey, entry.Category ?? "", entry.DisplayName,
                entry.Description, ActivityCatalogStableIds.DefinitionId(entry.ActivityTypeKey));
            var version = versions.Create(definition, entry.Version, entry.ProviderKey, entry.ProviderSchemaVersion,
                entry.ConsumerKey, entry.ConsumerSchemaVersion, serializer.SerializeToElement(entry.Descriptor),
                source.SourceKind, source.SourceId, entry.Inputs, entry.Outputs, entry.DesignFacets, entry.ExecutionType,
                ActivityCatalogStableIds.VersionId(entry.ActivityTypeKey, entry.Version));
            _store.Versions.Add(version.Id, (ActivityDefinitionVersionModel)version);
        }
    }

    public ActivityNode Bind<T>(ActivityNode node) => node with
    {
        ActivityVersionId = _store.Versions.Values.Single(v => v.Definition.ActivityTypeKey == ActivityAttribute.KeyOf(typeof(T))).Id
    };

    public void Replace(string id, Func<ActivityDefinitionVersionModel, ActivityDefinitionVersionModel> change) =>
        _store.Versions[id] = change(_store.Versions[id]);

    public async Task<ICollection<ValidationError>> ValidateAsync(ActivityNode node)
    {
        var validating = new DraftValidating(new Example.Draft(node));
        await Services.GetRequiredService<ExecuteValidations>().Handle(validating, CancellationToken.None);
        return validating.Errors;
    }

    public void Dispose()
    {
        _scope.Dispose();
        _provider.Dispose();
    }

    private sealed class UnusedIdentity : IIdentityGenerator
    {
        public string Generate() => throw new InvalidOperationException("Reconciliation must supply a stable ID.");
    }

    private sealed class VersionStore : IActivityDefinitionLookup
    {
        public Dictionary<string, ActivityDefinitionVersionModel> Versions { get; } = [];

        public Task<IActivityDefinitionVersion?> FindVersion(string versionId, CancellationToken cancellationToken = default)
            => Task.FromResult<IActivityDefinitionVersion?>(Versions.GetValueOrDefault(versionId));

        public Task<IActivityDefinitionVersion> GetVersion(string versionId, CancellationToken cancellationToken = default)
            => Task.FromResult<IActivityDefinitionVersion>(Versions[versionId]);

        public Task<IActivityDefinition> GetDefinition(string idOrActivityTypeKey, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<IEnumerable<IActivityDefinition>> ListDefinitions(string? id = null, string? category = null,
            string? searchTerm = null, string? displayName = null, string? description = null, bool? tenantAgnostic = null, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();

        public Task<IEnumerable<ActivityDefinitionVersionSummary>> ListVersions(string definitionId,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
