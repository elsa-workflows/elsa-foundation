using System.Text.Json;
using Elsa.Activities.Design.Core.Models;
using Elsa.Workflows.Publishing.Services;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Design.Persistence.Core.Entities;
using Elsa.Workflows.Publishing.Core.Models;
using Elsa.Workflows.Publishing.Core.Services;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed class PublicationSnapshotReviewServiceTests
{
    private readonly PublicationSnapshotReviewService _service = new(TimeProvider.System, new InMemoryPublicationSnapshotReviewStore());
    private readonly WorkflowDefinitionState _state = WorkflowDefinitionState.Empty;

    [Fact]
    public void Empty_candidate_has_a_fixed_first_stable_hash()
    {
        // SHA-256 independently pinned from the canonical empty layout/state JSON projection.
        Assert.True("sha256:eb53c973042b5f07e7fb6a0d30beec54afb06efbd225a90ded92a95a73c85c12" == _service.ComputeCandidateHash(_state, []),
            "PublicationSnapshotReviewService empty candidate: first-stable hash freeze; changes require an explicit identity/migration decision.");
    }

    [Fact]
    public void Candidate_hash_is_stable_across_opaque_layout_property_order()
    {
        var first = Layout("""{"zoom":1.0,"label":"\u0074est"}""");
        var second = Layout("""{"label":"test","zoom":1e0}""");

        Assert.Equal(_service.ComputeCandidateHash(_state, first), _service.ComputeCandidateHash(_state, second));
    }

    [Fact]
    public void Candidate_hash_distinguishes_exact_data_and_opaque_node_identity()
    {
        var first = Layout("""{"n":100000000000000000000000000000000000001,"nil":null,"items":[1,2]}""");
        foreach (var changed in new[]
                 {
                     """{"n":100000000000000000000000000000000000002,"nil":null,"items":[1,2]}""",
                     """{"n":100000000000000000000000000000000000001,"items":[1,2]}""",
                     """{"n":100000000000000000000000000000000000001,"nil":null,"items":[2,1]}""",
                     """{"N":100000000000000000000000000000000000001,"nil":null,"items":[1,2]}"""
                 })
            Assert.NotEqual(_service.ComputeCandidateHash(_state, first), _service.ComputeCandidateHash(_state, Layout(changed)));
        Assert.NotEqual(_service.ComputeCandidateHash(_state, [first[0] with { NodeId = "node\ud800" }]),
            _service.ComputeCandidateHash(_state, [first[0] with { NodeId = "node\ufffd" }]));
    }

    [Fact]
    public void Candidate_hash_includes_structured_workflow_input_default_and_input_metadata()
    {
        var input = new InputDefinition("order", "Order", new("Any"), null, "Order", null, false, DefaultSyntax: "Literal");
        var first = input with { DefaultValue = JsonSerializer.Deserialize<JsonElement>("""{"id":100000000000000000000000000000000000001,"lines":[1,2]}""") };
        var equivalent = input with { DefaultValue = JsonSerializer.Deserialize<JsonElement>("""{"lines":[1,2],"id":100000000000000000000000000000000000001}""") };
        var changed = input with { DefaultValue = JsonSerializer.Deserialize<JsonElement>("""{"id":100000000000000000000000000000000000002,"lines":[1,2]}""") };

        Assert.Equal(HashInput(first), HashInput(equivalent));
        Assert.NotEqual(HashInput(first), HashInput(changed));
        Assert.NotEqual(HashInput(first), HashInput(first with { DisplayName = "Order details" }));
    }

    [Fact]
    public void Candidate_hash_distinguishes_explicit_json_null_from_absence()
    {
        var input = new InputDefinition("order", "Order", new("Any"), null, "Order", null, false);
        var nullValue = JsonSerializer.Deserialize<JsonElement>("null");
        var literal = input with { DefaultSyntax = "Literal" };

        Assert.Equal(HashInput(input), HashInput(input with { DefaultValue = nullValue }));
        Assert.NotEqual(HashInput(literal), HashInput(literal with { DefaultValue = nullValue }));
    }

    [Fact]
    public async Task Token_is_single_use_and_rejects_authority_changes()
    {
        var hash = _service.ComputeCandidateHash(_state, []);
        var plan = Plan(slotRevision: 3, activePublicationId: "publication-1");
        var issued = await _service.IssueAsync(hash, plan);

        await _service.ValidateAndConsumeAsync(issued.PreflightToken, hash, plan);

        await Assert.ThrowsAsync<PublicationSnapshotReviewException>(() =>
            _service.ValidateAndConsumeAsync(issued.PreflightToken, hash, plan).AsTask());

        var changed = Plan(slotRevision: 4, activePublicationId: "publication-2");
        var fresh = await _service.IssueAsync(hash, plan);
        await Assert.ThrowsAsync<PublicationSnapshotReviewException>(() =>
            _service.ValidateAndConsumeAsync(fresh.PreflightToken, hash, changed).AsTask());
    }

    [Fact]
    public async Task Token_is_bound_to_tenant_and_tampering_is_rejected()
    {
        var hash = _service.ComputeCandidateHash(_state, []);
        var issued = await _service.IssueAsync(hash, Plan(0, null!), tenantId: "tenant-a");

        await Assert.ThrowsAsync<PublicationSnapshotReviewException>(() =>
            _service.GetAsync(issued.PreflightToken, "tenant-b").AsTask());
        await Assert.ThrowsAsync<PublicationSnapshotReviewException>(() =>
            _service.GetAsync(issued.PreflightToken + "x", "tenant-a").AsTask());
    }

    [Fact]
    public async Task Token_issued_by_one_replica_is_consumed_once_by_another()
    {
        var reviews = new InMemoryPublicationSnapshotReviewStore();
        var firstReplica = new PublicationSnapshotReviewService(TimeProvider.System, reviews);
        var secondReplica = new PublicationSnapshotReviewService(TimeProvider.System, reviews);
        var hash = firstReplica.ComputeCandidateHash(_state, []);
        var plan = Plan(3, "publication-1");
        var issued = await firstReplica.IssueAsync(hash, plan, tenantId: "tenant-a");

        await secondReplica.ValidateAndConsumeAsync(issued.PreflightToken, hash, plan, "tenant-a");
        await Assert.ThrowsAsync<PublicationSnapshotReviewException>(() =>
            firstReplica.ValidateAndConsumeAsync(issued.PreflightToken, hash, plan, "tenant-a").AsTask());
    }

    [Fact]
    public async Task Expired_abandoned_tokens_are_rejected_and_cleaned_before_capacity_is_reused()
    {
        var clock = new ManualTimeProvider(DateTimeOffset.Parse("2026-07-13T12:00:00Z"));
        var reviews = new InMemoryPublicationSnapshotReviewStore(capacity: 1);
        var service = new PublicationSnapshotReviewService(clock, reviews);
        var hash = service.ComputeCandidateHash(_state, []);
        var plan = Plan(0, null!);
        var expired = await service.IssueAsync(hash, plan);
        clock.Advance(TimeSpan.FromMinutes(16));

        await Assert.ThrowsAsync<PublicationSnapshotReviewException>(() =>
            service.GetAsync(expired.PreflightToken).AsTask());
        var replacement = await service.IssueAsync(hash, plan);

        Assert.NotEqual(expired.PreflightToken, replacement.PreflightToken);
    }

    private string HashInput(InputDefinition input) => _service.ComputeCandidateHash(_state with { Inputs = [input] }, []);

    private static DesignMetadataRecord[] Layout(string additionalProperties) =>
        [new("node-1", 10, 20, AdditionalProperties: JsonDocument.Parse(additionalProperties).RootElement.Clone())];

    private static WorkflowPublicationPreflightPlan Plan(long slotRevision, string activePublicationId) =>
        new(
            new ResolvedPublicationAction(
                "definition-1", "snapshot", PublicationAction.Replace, "default",
                PublicationPolicySource.Workflow, PolicyRevision: 7),
            new WorkflowActivationSlot(
                WorkflowActivationSlotIdentity.Create("definition-1", "default"),
                "definition-1", "default", activePublicationId, WorkflowActivationSource.Publishing,
                slotRevision, DateTimeOffset.UnixEpoch),
            new PublicationPreflightResult(true, [], []),
            []);

    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utcNow;
        public void Advance(TimeSpan duration) => utcNow = utcNow.Add(duration);
    }
}
