using Elsa.Activities.Design.Core.Models;
using Elsa.Workflows.Publishing.Api.Services;
using Elsa.Workflows.Publishing.Core.Models;
using Xunit;
using Candidate = Elsa.Workflows.Publishing.Api.Tests.ActivityPublicationPreflightParityTests.Candidate;
using Scenario = Elsa.Workflows.Publishing.Api.Tests.ActivityPublicationPreflightParityTests.Scenario;

namespace Elsa.Workflows.Publishing.Api.Tests;

/// <summary>What a reviewed publication commits, and under which id.</summary>
public sealed class ActivityDefinitionPublisherCommitTests
{
    [Fact]
    public async Task Publication_freezes_typed_names_and_filters_unknown_source_identities()
    {
        var scenario = new Scenario(Candidate.Publishable,
            [new("boundary", "Original name", "Original context"), new("outer-node", "Must not leak")]);
        await scenario.PublishReviewedAsync("named-publication");
        var commit = Assert.Single(scenario.MaterialCommits);
        var frozen = Assert.Single(commit.SourceReference.ActivityPresentation);
        Assert.Equal("boundary", frozen.ExecutableNodeId);
        Assert.Equal("Original name", frozen.DisplayName);
        Assert.Equal("Original context", frozen.Description);
        Assert.Equal(2, commit.Design.Layout.ActivityPresentation.Count);
        scenario.Layout.ActivityPresentation = [new ActivityNodePresentationRecord("boundary", "Later draft name")];
        Assert.Equal("Original name", Assert.Single(commit.SourceReference.ActivityPresentation).DisplayName);
        Assert.Equal("Original name", Assert.Single(commit.Design.Layout.ActivityPresentation, record => record.NodeId == "boundary").DisplayName);
    }

    [Fact]
    public async Task Every_committed_row_carries_the_type_key_and_version_as_the_version_id()
    {
        var scenario = new Scenario(Candidate.Publishable);

        var receipt = await scenario.PublishReviewedAsync("publish-1");

        Assert.Equal(ActivityPublicationReceiptStatus.Applied, receipt.Status);
        Assert.Equal("test.activity@1.0.0", receipt.Outcome!.DefinitionVersionId);
        var commit = Assert.Single(scenario.Commits);
        Assert.Equal("test.activity@1.0.0", commit.CatalogVersion.Id);
        Assert.Equal("test.activity@1.0.0", commit.Publication.DefinitionVersionId);
        Assert.Equal("test.activity@1.0.0", commit.Layout.DefinitionVersionId);
    }

    [Fact]
    public async Task A_replay_returns_the_applied_receipt()
    {
        var scenario = new Scenario(Candidate.Publishable);
        await scenario.PublishReviewedAsync("publish-1");

        var replay = await scenario.PublishReviewedAsync("publish-1");

        Assert.Equal(ActivityPublicationReceiptStatus.Applied, replay.Status);
        Assert.Single(scenario.Commits);
    }
}
