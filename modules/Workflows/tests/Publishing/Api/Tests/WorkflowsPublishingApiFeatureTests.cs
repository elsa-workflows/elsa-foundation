using Elsa.Activities.Design.Core.Services;
using Elsa.Activities.Design.Persistence.Core.Stores;
using Elsa.Api.Capabilities.Contracts;
using Elsa.Mediator.Core.Contracts;
using Elsa.Workflows.Publishing.Api.Services;
using Elsa.Workflows.Publishing.Api;
using Elsa.Workflows.Publishing.Api.Capabilities;
using Elsa.Workflows.Publishing.Api.Handlers;
using Elsa.Workflows.Publishing.Core.Contracts;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Handlers;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed class WorkflowsPublishingApiFeatureTests
{
    [Fact]
    public void Advertises_mutation_free_snapshot_preflight()
    {
        var link = Assert.Single(
            PublishingApiCapabilities.BaseDeclaration.Links,
            candidate => candidate.Rel == "publication-snapshot-preflight");

        Assert.Equal("publishing/workflows/preflight", link.Href);
        Assert.False(link.Templated);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Offers_draft_and_version_activity_runs_together_when_the_host_dispatches_directly(bool readsResults)
    {
        var services = new ServiceCollection();
        var feature = new WorkflowsPublishingApiFeature();
        feature.ConfigureServices(services);
        Type[] direct = [typeof(IWorkflowStartDispatcher), typeof(IWorkflowTestScopeStore), typeof(IWorkflowDirectTestRunDispatcher),
            typeof(IWorkflowExecutionPartitionAccessor), typeof(IRuntimeExecutionIdGenerator), typeof(IActivityDefinitionStore),
            typeof(IActivityDefinitionDraftStore), typeof(IActivityDefinitionLayoutStore), typeof(IWorkflowExecutableInputValidator),
            typeof(IActivityDefinitionVersionPublicationStore)];
        foreach (var contract in readsResults ? direct.Append(typeof(IPublishedActivityTestRunReader)) : direct)
            services.AddSingleton(contract, _ => throw new NotSupportedException());
        feature.PostConfigureServices(services);

        await using var provider = services.BuildServiceProvider();
        var links = new List<string>();
        foreach (var source in provider.GetServices<IApiCapabilitySource>())
            links.AddRange((await source.GetCapabilitiesAsync()).SelectMany(item => item.Links).Select(link => link.Rel));
        Assert.Equal(readsResults, links.Contains("activity-draft-test-run-dispatch"));
        Assert.Equal(readsResults, links.Contains("activity-draft-test-run-idempotency-status"));
        Assert.Equal(readsResults, links.Contains("activity-version-test-run-dispatch"));
        Assert.Contains("workflow-draft-test-runs", links);
    }

    [Fact]
    public async Task Offers_no_test_run_when_the_host_composes_no_test_scope()
    {
        var services = new ServiceCollection();
        var feature = new WorkflowsPublishingApiFeature();
        feature.ConfigureServices(services);
        feature.PostConfigureServices(services);

        await using var provider = services.BuildServiceProvider();
        var links = new List<string>();
        foreach (var source in provider.GetServices<IApiCapabilitySource>())
            links.AddRange((await source.GetCapabilitiesAsync()).SelectMany(item => item.Links).Select(link => link.Rel));
        Assert.DoesNotContain(links, rel => rel.Contains("test-run", StringComparison.Ordinal));
        Assert.Equal(new PublishingTestRunRoutes(Workflow: false, Waits: false, Activity: false), provider.GetRequiredService<PublishingTestRunRoutes>());
        Assert.DoesNotContain(services, item => item.ServiceType == typeof(IWorkflowTestRunStarter));
        Assert.DoesNotContain(services, item => item.ServiceType == typeof(TestRunWaitOperations));
        Assert.DoesNotContain(services, item => item.ServiceType == typeof(IActivityDraftTestRunService));
    }

    [Fact]
    public void Records_its_in_memory_test_run_store_as_the_owner_only_when_it_added_it()
    {
        var composed = new ServiceCollection();
        new WorkflowsPublishingApiFeature().ConfigureServices(composed);
        var owner = PublishingPersistenceFamilyBackend.Find(composed, PublishingPersistenceFamilyBackend.ActivityDraftTestRuns);
        Assert.Equal(PublishingPersistenceFamilyBackend.InMemory, owner!.Name);
        Assert.True(owner.Owns(Assert.Single(composed, descriptor => descriptor.ServiceType == typeof(IActivityDraftTestRunStore))));

        // A host-provided store stays foreign, so a durable backend selected later refuses to replace it.
        var hostProvided = new ServiceCollection();
        hostProvided.AddSingleton<IActivityDraftTestRunStore, InMemoryActivityDraftTestRunStore>();
        new WorkflowsPublishingApiFeature().ConfigureServices(hostProvided);
        Assert.Null(PublishingPersistenceFamilyBackend.Find(hostProvided, PublishingPersistenceFamilyBackend.ActivityDraftTestRuns));
        Assert.Single(hostProvided, descriptor => descriptor.ServiceType == typeof(IActivityDraftTestRunStore));
    }

    [Fact]
    public void CompileRequest_PreservesPreTenantConstructorAndDeconstruction()
    {
        Assert.NotNull(typeof(WorkflowExecutableCompileRequest).GetConstructor(
        [
            typeof(string),
            typeof(WorkflowExecutableReferenceScope),
            typeof(DateTimeOffset),
            typeof(DateTimeOffset?),
            typeof(DateTimeOffset?),
            typeof(string),
            typeof(IReadOnlyDictionary<string, string>)
        ]));
        var request = new WorkflowExecutableCompileRequest(
            "version",
            WorkflowExecutableReferenceScope.Published,
            DateTimeOffset.UnixEpoch,
            DateTimeOffset.UnixEpoch,
            null,
            "artifact-",
            null,
            "tenant-a");
        var (versionId, _, _, _, _, artifactIdPrefix, _) = request;

        Assert.Equal("version", versionId);
        Assert.Equal("artifact-", artifactIdPrefix);
    }
}
