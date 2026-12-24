using Elsa.Workflows.Publishing.Api.Models;
using Elsa.Workflows.Publishing.Api.Services;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Exceptions;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;

namespace Elsa.Workflows.Publishing.Api.Tests;

public sealed partial class ActivityDraftTestRunServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Published_activity_reconciles_committed_result_and_distinguishes_retirement(bool loseAcknowledgement)
    {
        var kernel = new PublishedTestRuntime(loseAcknowledgement ? new IOException("Synthetic lost acknowledgement.") : null);
        var fixture = await CreateFixture(childTemplate: ValidChildTemplate(), includePublishedVersion: true, publishedRuntime: kernel);
        var version = fixture.PublishedVersion!.DefinitionVersionId;
        var request = new StartActivityVersionTestRun(version, "published-committed");

        var pending = await fixture.Service.StartVersionAsync(request);
        Assert.Equal("Pending", pending.ResultStatus);
        Assert.Equal(loseAcknowledgement ? "DispatchAmbiguous" : "DispatchAccepted", pending.Status);
        Assert.Null(pending.WorkflowExecutionId);
        Assert.Null(pending.Outputs);
        Assert.Null(pending.Outcome);
        Assert.Null(kernel.LastRequest!.WorkflowExecutionId);
        Assert.Null(kernel.LastRequest.IdempotencyKey);
        Assert.Equal(pending.TestRunId, kernel.LastRequest.TestScope!.ScopeId);
        Assert.Equal(pending.TestRunId, kernel.LastRequest.SourceSelection!.SourceReferenceId);

        var artifact = await fixture.Artifacts.FindAsync(pending.ArtifactId!);
        var ended = fixture.Clock.GetUtcNow();
        kernel.Evidence = new(new WorkflowExecutionState(
            "actual-kernel-execution", artifact!.Identity, WorkflowExecutionStatus.Completed, null, ended, ended,
            ended, ended, null, null, null, new Dictionary<string, string>()),
            "committed-outer", Json("""{"echo":"example","optional":null}"""), "Accepted");

        var available = await fixture.Service.StartVersionAsync(request);
        Assert.Equal("Available", available.ResultStatus);
        Assert.Equal("Completed", available.Status);
        Assert.Equal("actual-kernel-execution", available.WorkflowExecutionId);
        Assert.Equal("committed-outer", available.OuterActivityExecutionId);
        Assert.Equal("Accepted", available.Outcome);
        Assert.Equal("example", available.Outputs!.Value.GetProperty("echo").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, available.Outputs.Value.GetProperty("optional").ValueKind);
        Assert.Equal(1, kernel.DispatchCount);

        fixture.Clock.Advance(ActivityDraftTestRunService.DefaultRetention);
        var retained = await fixture.Service.GetVersionByIdempotencyKeyAsync(version, request.IdempotencyKey);
        Assert.True(retained.Expiration.SourceReferenceExpired);
        Assert.True(retained.Expiration.EvidenceRetained);
        Assert.Equal("Available", retained.ResultStatus);

        kernel.Evidence = null;
        var missing = await fixture.Service.GetAsync(pending.TestRunId);
        Assert.Equal("Unavailable", missing.ResultStatus);
        Assert.Null(missing.Outputs);
        Assert.Null(missing.Outcome);

        Assert.Contains(pending.TestRunId,
            await fixture.References.DeleteExpiredOrRetiredAsync(new(), fixture.Clock.GetUtcNow()));
        kernel.Retired = true;
        var retired = await fixture.Service.StartVersionAsync(request);
        Assert.Equal("Expired", retired.ResultStatus);
        Assert.False(retired.Expiration.EvidenceRetained);
        Assert.False(retired.Expiration.SourceReferenceRetained);
        Assert.Equal(1, kernel.DispatchCount);
    }

    [Fact]
    public async Task A_version_the_runtime_cannot_run_is_refused_with_its_reason_and_not_offered_again()
    {
        const string reason = "This host runs Acme.Lookup 1.1.0, not the selected version 1.0.0.";
        var kernel = new PublishedTestRuntime(new WorkflowExecutableStartRejectedException(
            WorkflowExecutableStartRejectionCategory.Policy, "activity-test.refused", reason));
        var fixture = await CreateFixture(childTemplate: ValidChildTemplate(), includePublishedVersion: true, publishedRuntime: kernel);
        var request = new StartActivityVersionTestRun(fixture.PublishedVersion!.DefinitionVersionId, "not-installed");

        var refused = await fixture.Service.StartVersionAsync(request);
        var repeated = await fixture.Service.StartVersionAsync(request);

        Assert.Equal("Failed", refused.ResultStatus);
        Assert.Equal("runtime.start.activity-test.refused", refused.Failure!.Code);
        Assert.Equal(reason, refused.Failure.Message);
        Assert.Null(refused.WorkflowExecutionId);
        Assert.Equal(refused.TestRunId, repeated.TestRunId);
        Assert.Equal(1, kernel.DispatchCount);
    }

    [Fact]
    public async Task An_activity_catalogued_for_the_shell_starts_from_any_tenant()
    {
        var kernel = new PublishedTestRuntime();
        var fixture = await CreateFixture(childTemplate: ValidChildTemplate(), includePublishedVersion: true, publishedRuntime: kernel,
            cataloguedForShell: true);

        var started = await fixture.Service.StartVersionAsync(new(fixture.PublishedVersion!.DefinitionVersionId, "shell-catalogue"));

        Assert.Equal("DispatchAccepted", started.Status);
        Assert.Equal(1, kernel.DispatchCount);
    }

    private sealed class PublishedTestRuntime(Exception? dispatchFailure = null) : ITestRunDispatcher, IWorkflowDirectTestRunDispatcher,
        IPublishedActivityTestRunReader
    {
        public PublishedActivityTestRunEvidence? Evidence { get; set; }
        public bool Retired { get; set; }
        public bool WasCalled => DispatchCount > 0;
        public int DispatchCount { get; private set; }
        public WorkflowExecutionStartDispatchRequest? LastRequest { get; private set; }

        public ValueTask<WorkflowExecutionStartDispatchResult> DispatchAsync(WorkflowExecutionStartDispatchRequest request,
            WorkflowExecutableReferenceScope requiredScope, WorkflowExecutionCommandDispatchOptions? dispatchOptions,
            CancellationToken cancellationToken)
        {
            LastRequest = request;
            DispatchCount++;
            if (dispatchFailure is not null) throw dispatchFailure;
            var admittedId = request.TestScope!.ScopeId;
            return ValueTask.FromResult(new WorkflowExecutionStartDispatchResult(
                admittedId, new(request.ArtifactId, "def", "version", "1.0", "hash"),
                new("accepted-envelope", admittedId, WorkflowExecutionCommandDispatchStatus.Accepted, DateTimeOffset.UtcNow),
                new(admittedId, "test-agent", "test-provider", WorkflowExecutionActorStatus.Active,
                    WorkflowExecutionActorCapabilities.None, DateTimeOffset.UtcNow)));
        }

        public ValueTask<PublishedActivityTestRunEvidence?> ReadAsync(WorkflowTestScopeRecord scope, string artifactId, string definitionId,
            string versionId, CancellationToken cancellationToken) => ValueTask.FromResult(Evidence);

        public bool SupportsTrigger(string driverId) => false;

        public ValueTask<WorkflowDirectTestRunObservation?> ObserveAsync(WorkflowTestScopeRecord scope, WorkflowExecutableSourceReference source,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<bool> WasCommittedRootRetiredAsync(WorkflowTestScopeRecord scope, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Retired);

        public ValueTask RequestStopAsync(WorkflowTestScope scope, string workflowExecutionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public ValueTask<bool> IsStoppedAsync(WorkflowTestScope scope, string workflowExecutionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
