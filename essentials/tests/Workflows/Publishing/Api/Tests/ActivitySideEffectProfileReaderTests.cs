using Elsa.Activities;
using System.Text.Json;
using Elsa.Activities.Compensation;
using Elsa.Activities.Compensation.Activities;
using Elsa.Activities.Design.Persistence.Core.Entities;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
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
/// executable compiler would pin: the profile a registered activity declares, External for an unmarked one and for a
/// reusable graph activity, and none for an unknown version.
/// </summary>
public sealed class ActivitySideEffectProfileReaderTests
{
    private static readonly ActivityDefinitionVersion ReplaySafeVersion = SecretBindingCompilerFixture.RegisteredActivityVersion(typeof(ReplaySafeLeafActivity), "activity-replay-safe");
    private static readonly ActivityDefinitionVersion UnmarkedVersion = SecretBindingCompilerFixture.RegisteredActivityVersion(typeof(UnmarkedLeafActivity), "activity-unmarked");
    private static readonly ActivityDefinitionVersion SequenceVersion = SecretBindingCompilerFixture.RegisteredActivityVersion(
        typeof(Elsa.Activities.Sequence.Activities.Sequence), "activity-sequence");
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
        Assert.Equal(expected, await Reader.ReadAsync(activityVersionId));
    }

    [Theory]
    [InlineData("activity-missing")]
    [InlineData("")]
    public async Task An_unknown_version_has_no_profile(string activityVersionId)
    {
        Assert.Null(await Reader.ReadAsync(activityVersionId));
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

    private static ActivitySideEffectProfileReader Reader => new(new VersionStore([ReplaySafeVersion, UnmarkedVersion, SequenceVersion, GraphVersion]));

    [Activity("Tests.ReplaySafeLeafActivity"), Version("1.0.0")]
    [ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
    private sealed class ReplaySafeLeafActivity : Activity<ActivityUnit>
    {
        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(ActivityUnit.Value));
    }

    [Activity("Tests.UnmarkedLeafActivity"), Version("1.0.0")]
    private sealed class UnmarkedLeafActivity : Activity<ActivityUnit>
    {
        protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context) =>
            ValueTask.FromResult(Complete(ActivityUnit.Value));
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
