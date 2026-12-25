using System.Text.Json;
using Elsa.Activities.Compensation;
using Elsa.Activities.Compensation.Activities;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Activities.Runtime.Core.Abstractions;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Contracts;
using Elsa.Activities.Runtime.Core.Models;
using Elsa.Primitives.Exceptions;
using Elsa.Primitives.Models;
using Elsa.Serialization.Core;
using Elsa.Workflows.Publishing;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Runtime.KernelHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Publishing.Api.Tests;

/// <summary>
/// Spec 261 FR-513 (T512): the design-time side-effect profile reader gives an activity version the profile the
/// executable compiler would pin, by the same attribute rule: a ReplaySafe CLR activity, an unmarked one (External), a
/// reusable graph activity (External), and an unknown version or a CLR type that is not loaded (no profile).
/// </summary>
public sealed class ActivitySideEffectProfileReaderTests
{
    private static readonly ActivityDefinitionVersion ReplaySafeVersion = ClrVersion("activity-replay-safe", typeof(ReplaySafeLeafActivity));
    private static readonly ActivityDefinitionVersion UnmarkedVersion = ClrVersion("activity-unmarked", typeof(UnmarkedLeafActivity));
    private static readonly ActivityDefinitionVersion SequenceVersion = SecretBindingCompilerFixture.RegisteredActivityVersion(
        typeof(Elsa.Activities.Sequence.Activities.Sequence), "activity-sequence");
    private static readonly ActivityDefinitionVersion GhostVersion = ClrVersion("activity-ghost", alias: "Test.NotLoaded");
    private static readonly ActivityDefinitionVersion GraphVersion = new("1.0.0", "activity-graph-definition")
    {
        Id = "activity-graph",
        ProviderKey = WellKnownRuntimeActivityConsumers.GraphActivity,
        ProviderSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
        ConsumerKey = WellKnownRuntimeActivityConsumers.GraphActivity,
        ConsumerSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
        DescriptorPayload = JsonSerializer.SerializeToElement(new { type = "graph" }),
        Inputs = []
    };

    [Theory]
    [InlineData("activity-replay-safe", SideEffectProfile.ReplaySafe)]
    [InlineData("activity-unmarked", SideEffectProfile.External)]
    [InlineData("activity-graph", SideEffectProfile.External)]
    [InlineData("activity-sequence", SideEffectProfile.ReplaySafe)]
    public async Task A_resolvable_version_gets_the_profile_the_compiler_pins(string activityVersionId, SideEffectProfile expected)
    {
        Assert.Equal(expected, await NewReader().ReadAsync(activityVersionId));
    }

    [Theory]
    [InlineData("activity-missing")]
    [InlineData("activity-ghost")]
    [InlineData("")]
    public async Task An_unknown_version_or_an_unloaded_type_has_no_profile(string activityVersionId)
    {
        Assert.Null(await NewReader().ReadAsync(activityVersionId));
    }

    [Theory]
    [InlineData("1.0.0", SideEffectProfile.ReplaySafe)]
    [InlineData("2.0.0", SideEffectProfile.External)]
    [InlineData("3.0.0", null)]
    public async Task A_versioned_warning_uses_the_same_registration_as_publication(string typeVersion, SideEffectProfile? expected)
    {
        const string alias = "Tests.VersionedCompensationSideEffects";
        var typeRegistry = TestWellKnownTypeRegistry.Create();
        typeRegistry.RegisterType(typeof(ReplaySafeFirstMajor), alias);
        var version = ClrVersion("activity-versioned", alias: alias, typeVersion: typeVersion);
        RuntimeActivityRegistration[] registrations = [new(typeof(ReplaySafeFirstMajor)), new(typeof(ExternalSecondMajor))];
        var reader = new ActivitySideEffectProfileReader(new VersionStore([version]), typeRegistry, registrations);

        Assert.Equal(expected, await reader.ReadAsync(version.Id));
    }

    [Fact]
    public void The_publishing_composition_hands_the_compiler_the_script_read_resolver()
    {
        // Spec 1222: without the resolver the compiler pins nothing, and every variables.X read fails at run time.
        // Publishing depends on the design validations feature, which registers it.
        var attribute = (CShells.Features.ShellFeatureAttribute)Attribute.GetCustomAttribute(typeof(WorkflowsPublishingFeature), typeof(CShells.Features.ShellFeatureAttribute))!;
        Assert.Contains("WorkflowDesignValidations", attribute.DependsOn!.Cast<object>().Select(dependency => dependency.ToString()));
        var services = new ServiceCollection();
        new Elsa.Workflows.Design.Validations.WorkflowDesignValidationsFeature().ConfigureServices(services);
        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(Elsa.Workflows.Design.Validations.Services.ScriptVariableReadResolver));
        Assert.Contains(typeof(ExecutableNodeCompiler).GetConstructors().SelectMany(constructor => constructor.GetParameters()),
            parameter => parameter.ParameterType == typeof(Elsa.Workflows.Design.Validations.Services.ScriptVariableReadResolver));
    }

    [Fact]
    public async Task The_publishing_reader_preserves_the_installed_compensation_profile_and_its_pin()
    {
        const string key = "Elsa.CompensationScope";
        var type = typeof(CompensationScope);
        var pin = ActivityTypeMetadata.GetRegisteredVersion(type);
        var installed = ClrVersion("compensation-installed", alias: key, typeVersion: pin);
        var incompatible = ClrVersion("compensation-incompatible", alias: key, typeVersion: "999.0.0");
        var typeRegistry = TestWellKnownTypeRegistry.Create();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IWellKnownTypeRegistry>(typeRegistry);
        services.AddSingleton<IActivityDefinitionVersionStore>(new VersionStore([installed, incompatible]));
        new ActivitiesCompensationFeature().ConfigureServices(services);
        new WorkflowsRuntimeKernelFeature().ConfigureServices(services);
        new WorkflowsPublishingFeature().ConfigureServices(services);
        using var root = services.BuildServiceProvider();
        using var scope = root.CreateScope();
        var reader = Assert.IsType<ActivitySideEffectProfileReader>(
            scope.ServiceProvider.GetRequiredService<IActivitySideEffectProfileReader>());

        Assert.Equal(SideEffectProfile.ReplaySafe, await reader.ReadAsync(installed.Id));

        typeRegistry.RegisterType(type, key);
        Assert.Null(await reader.ReadAsync(incompatible.Id));
    }

    private static ActivitySideEffectProfileReader NewReader()
    {
        var registry = TestWellKnownTypeRegistry.Create();
        registry.RegisterType(typeof(ReplaySafeLeafActivity), TypeAliasConvention.CanonicalAlias(typeof(ReplaySafeLeafActivity)));
        registry.RegisterType(typeof(UnmarkedLeafActivity), TypeAliasConvention.CanonicalAlias(typeof(UnmarkedLeafActivity)));
        return new ActivitySideEffectProfileReader(new VersionStore([ReplaySafeVersion, UnmarkedVersion, SequenceVersion, GhostVersion, GraphVersion]), registry);
    }

    private static ActivityDefinitionVersion ClrVersion(string id, Type? activityType = null, string? alias = null, string typeVersion = "1.0.0") =>
        new(typeVersion, $"{id}-definition")
        {
            Id = id,
            ProviderKey = WellKnownRuntimeActivityConsumers.ClrActivity,
            ProviderSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
            ConsumerKey = WellKnownRuntimeActivityConsumers.ClrActivity,
            ConsumerSchemaVersion = RuntimeActivityDescriptor.InitialSchemaVersion,
            DescriptorPayload = Elsa.Serialization.Core.JsonConversionContract.SerializeToElement(new ClrActivityDescriptor(alias ?? TypeAliasConvention.CanonicalAlias(activityType!))),
            Inputs = []
        };

    [ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
    private sealed class ReplaySafeLeafActivity : Activity<ActivityUnit>
    {
        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(ActivityUnit.Value));
    }

    private sealed class UnmarkedLeafActivity : Activity<ActivityUnit>
    {
        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(ActivityTransition.Complete(ActivityUnit.Value));
    }

    [Activity("Tests.VersionedCompensationSideEffects")]
    [Version("1.0.0")]
    [ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
    private sealed class ReplaySafeFirstMajor : Activity<ActivityUnit>
    {
        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context) =>
            throw new InvalidOperationException("Reading an activity profile must not execute it.");
    }

    [Activity("Tests.VersionedCompensationSideEffects")]
    [Version("2.0.0")]
    private sealed class ExternalSecondMajor : Activity<ActivityUnit>
    {
        protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context) =>
            throw new InvalidOperationException("Reading an activity profile must not execute it.");
    }

    // Throws for a missing version, as the persistence stores do.
    private sealed class VersionStore(IReadOnlyList<ActivityDefinitionVersion> items) : IActivityDefinitionVersionStore
    {
        public Task<ActivityDefinitionVersion> GetAsync(string versionId, CancellationToken cancellationToken = default) =>
            Task.FromResult(items.FirstOrDefault(item => item.Id == versionId) ?? throw EntityNotFoundException.ForEntity(typeof(ActivityDefinitionVersion), versionId));

        public Task<ActivityDefinitionVersion> GetWithDefinitionAsync(string versionId, CancellationToken cancellationToken = default) =>
            GetAsync(versionId, cancellationToken);

        public Task<ActivityDefinitionVersion?> FindByDefinitionAndSortKeyAsync(string definitionId, string semVerSortKey, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ActivityDefinitionVersion>> ListByDefinitionAsync(string definitionId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ActivityDefinitionVersion>> ListByDefinitionIdsAsync(IEnumerable<string> definitionIds, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ActivityDefinitionVersion>> ListAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
