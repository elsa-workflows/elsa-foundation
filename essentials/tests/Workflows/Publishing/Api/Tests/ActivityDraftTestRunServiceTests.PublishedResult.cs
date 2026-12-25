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
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Activity_run_reconciles_committed_result_and_distinguishes_retirement(bool draft, bool loseAcknowledgement)
    {
        var kernel = new PublishedTestRuntime(loseAcknowledgement ? new IOException("Synthetic lost acknowledgement.") : null);
        var fixture = await CreateFixture(childTemplate: ValidChildTemplate(), includePublishedVersion: true, publishedRuntime: kernel);
        var version = fixture.PublishedVersion!.DefinitionVersionId;
        const string key = "activity-committed";
        Task<ActivityDraftTestRunView> StartAsync() => draft
            ? fixture.Service.StartAsync(new(fixture.Draft.Id, fixture.Draft.Revision, key))
            : fixture.Service.StartVersionAsync(new(version, key));

        var pending = await StartAsync();
        Assert.Equal("Pending", pending.ResultStatus);
        Assert.Equal(loseAcknowledgement ? "DispatchAmbiguous" : "DispatchAccepted", pending.Status);
        Assert.Null(pending.WorkflowExecutionId);
        Assert.Null(pending.Outputs);
        Assert.Null(pending.Outcome);
        Assert.Null(kernel.LastRequest!.WorkflowExecutionId);
        Assert.Null(kernel.LastRequest.IdempotencyKey);
        Assert.Equal(pending.TestRunId, kernel.LastRequest.TestScope!.ScopeId);
        Assert.Equal(pending.TestRunId, kernel.LastRequest.SourceSelection!.SourceReferenceId);

        var source = Assert.Single(await fixture.References.ListAllAsync(), item => item.SourceReferenceId == pending.TestRunId);
        Assert.Equal(pending.RequestedAt, source.CreatedAt);
        Assert.Equal(fixture.Draft.DefinitionId, source.DefinitionId);
        Assert.Equal(draft ? "ActivityDraftTestRun" : "ActivityDefinitionVersionTestRun", source.SourceKind);
        Assert.Equal(draft ? fixture.Draft.Id : version, source.SourceId);
        Assert.Equal(draft ? "4" : fixture.PublishedVersion.Version, source.SourceVersion);
        Assert.Equal(new ActivityTestRunSource(source.SourceKind, source.SourceId!, pending.ArtifactId!, source.DefinitionId!, source.DefinitionVersionId!),
            kernel.LastSource);

        var artifact = await fixture.Artifacts.FindAsync(pending.ArtifactId!);
        Assert.True(IPublishedActivityTestRunReader.IsActivityScope(artifact!.CompatibilityMetadata["runtime.scope"]));
        var ended = fixture.Clock.GetUtcNow();
        kernel.Evidence = new(new WorkflowExecutionState(
            "actual-kernel-execution", artifact.Identity, WorkflowExecutionStatus.Completed, null, ended, ended,
            ended, ended, null, null, null, new Dictionary<string, string>()),
            "committed-outer", Json("""{"echo":"example","optional":null}"""), "Accepted");

        var available = await StartAsync();
        Assert.Equal("Available", available.ResultStatus);
        Assert.Equal("Completed", available.Status);
        Assert.Equal("actual-kernel-execution", available.WorkflowExecutionId);
        Assert.Equal("committed-outer", available.OuterActivityExecutionId);
        Assert.Equal("Accepted", available.Outcome);
        Assert.Equal("example", available.Outputs!.Value.GetProperty("echo").GetString());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, available.Outputs.Value.GetProperty("optional").ValueKind);
        Assert.Equal(1, kernel.DispatchCount);

        fixture.Clock.Advance(ActivityDraftTestRunService.DefaultRetention);
        var retained = draft
            ? await fixture.Service.GetByIdempotencyKeyAsync(fixture.Draft.Id, key)
            : await fixture.Service.GetVersionByIdempotencyKeyAsync(version, key);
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
        var retired = await StartAsync();
        Assert.Equal("Expired", retired.ResultStatus);
        Assert.False(retired.Expiration.EvidenceRetained);
        Assert.False(retired.Expiration.SourceReferenceRetained);
        Assert.Equal(1, kernel.DispatchCount);
    }

    [Fact]
    public async Task Draft_run_refuses_a_value_of_the_wrong_type_before_dispatch()
    {
        var kernel = new PublishedTestRuntime();
        var contract = new Elsa.Activities.Design.Core.Models.ActivityContract("1",
            [new("count", "Count", new("Int32"), IsRequired: false, IsNullable: false, null, "elsa.json")], [], []);
        var fixture = await CreateFixture(childTemplate: ValidChildTemplate(), publicContract: contract, publishedRuntime: kernel);

        var refused = await fixture.Service.StartAsync(new(fixture.Draft.Id, fixture.Draft.Revision, "text-count",
            new Dictionary<string, ActivityDraftTestRunInput> { ["count"] = new("Present", Json("\"text\"")) }));

        Assert.Equal("ValidationRejected", refused.Status);
        Assert.Equal("Failed", refused.ResultStatus);
        Assert.Equal("activity.test-run.input-invalid", refused.Failure!.Code);
        Assert.Equal("count", Assert.Single(refused.Failure.Diagnostics).Location?.ReferenceKey);
        Assert.False(kernel.WasCalled);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_run_marks_the_value_of_a_password_input_as_sensitive(bool draft)
    {
        var contract = new Elsa.Activities.Design.Core.Models.ActivityContract("1",
        [
            new("token", "Token", new("String"), IsRequired: false, IsNullable: true, null, "elsa.json", UiHint: "password"),
            new("note", "Note", new("String"), IsRequired: false, IsNullable: true, null, "elsa.json")
        ], [], []);
        var fixture = await CreateFixture(childTemplate: ValidChildTemplate(), includePublishedVersion: true, publicContract: contract,
            publishedRuntime: new PublishedTestRuntime());
        var inputs = new Dictionary<string, ActivityDraftTestRunInput> { ["token"] = new("Present", Json("\"secret\"")), ["note"] = new("Present", Json("\"text\"")) };

        var run = draft
            ? await fixture.Service.StartAsync(new(fixture.Draft.Id, fixture.Draft.Revision, "password", inputs))
            : await fixture.Service.StartVersionAsync(new(fixture.PublishedVersion!.DefinitionVersionId, "password", inputs));

        var bindings = (await fixture.Artifacts.FindAsync(run.ArtifactId!))!.RootActivity.InputBindings;
        Assert.True(bindings["token"].EffectivePolicy.IsSensitive);
        Assert.True(bindings["token"].Literal!.Policy.IsSensitive);
        Assert.False(bindings["note"].EffectivePolicy.IsSensitive);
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

    private sealed class PublishedTestRuntime(Exception? dispatchFailure = null) : ITestRunDispatcher,
        IPublishedActivityTestRunReader
    {
        public PublishedActivityTestRunEvidence? Evidence { get; set; }
        public bool Retired { get; set; }
        public bool WasCalled => DispatchCount > 0;
        public int DispatchCount { get; private set; }
        public WorkflowExecutionStartDispatchRequest? LastRequest { get; private set; }
        public ActivityTestRunSource? LastSource { get; private set; }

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

        public ValueTask<PublishedActivityTestRunEvidence?> ReadAsync(WorkflowTestScopeRecord scope, ActivityTestRunSource source,
            CancellationToken cancellationToken)
        {
            LastSource = source;
            return ValueTask.FromResult(Evidence);
        }

        public bool SupportsTrigger(string driverId) => false;

        public ValueTask<WorkflowDirectTestRunObservation?> ObserveAsync(WorkflowTestScopeRecord scope, WorkflowExecutableSourceReference source,
            CancellationToken cancellationToken) => throw new NotSupportedException();

        public ValueTask<bool> WasCommittedRootRetiredAsync(WorkflowTestScopeRecord scope, CancellationToken cancellationToken) =>
            ValueTask.FromResult(Retired);

        public ValueTask RequestStopAsync(WorkflowTestScope scope, string workflowExecutionId, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }
}
