using Elsa.Workflows.Runtime.Api.Requests;
using Elsa.Workflows.Runtime.Inspection.Core;
using System.Text.Json;
using Elsa.Workflows.Runtime.Api.Contracts;
using Elsa.Workflows.Runtime.Api.Services;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Services.ActivityExecutions;
using Elsa.Workflows.Runtime.Services.Executions;
using Xunit;

namespace Elsa.Workflows.Runtime.Tests;

public sealed class ActivityExecutionValuePayloadReaderTests
{
    [Fact]
    public async Task Payload_resolution_requires_a_separate_permission_and_audits_denial_without_payload()
    {
        var harness = await Harness.CreateAsync(canResolve: false);

        var result = await harness.Reader.ReadAsync("wf", "outer", "value-1", ValueFormat.Snapshot, default);

        Assert.Equal(ActivityExecutionValuePayloadReadOutcome.Denied, result.Outcome);
        var audit = Assert.Single(harness.Audit.Records);
        Assert.Equal("denied", audit.Outcome);
        Assert.Equal("value-1", audit.EvidenceId);
        Assert.Equal("subject-1", audit.AuditSubject);
        Assert.Equal("request-1", audit.RequestCorrelationId);
    }

    [Fact]
    public async Task Authorized_payload_resolution_returns_exact_capture_and_audits_success()
    {
        var harness = await Harness.CreateAsync(canResolve: true);

        var result = await harness.Reader.ReadAsync("wf", "outer", "value-1", ValueFormat.Snapshot, default);

        Assert.Equal(ActivityExecutionValuePayloadReadOutcome.Resolved, result.Outcome);
        Assert.Equal(42, result.Value!.Payload.GetInt32());
        Assert.Equal("Payload", result.Value.CaptureMode);
        Assert.Equal("resolved", Assert.Single(harness.Audit.Records).Outcome);
    }

    [Fact]
    public async Task Payload_resolution_uses_one_validated_attribution_snapshot_for_grant_and_audit()
    {
        var authorization = new ChangingSubjectAuthorization("subject-before-grant", "");
        var harness = await Harness.CreateAsync(canResolve: true, authorization: authorization);

        var result = await harness.Reader.ReadAsync("wf", "outer", "value-1", ValueFormat.Snapshot, default);

        Assert.Equal(ActivityExecutionValuePayloadReadOutcome.Resolved, result.Outcome);
        Assert.Equal("subject-before-grant", Assert.Single(harness.Audit.Records).AuditSubject);
        Assert.Equal(1, authorization.AuditSubjectReads);
    }

    [Fact]
    public async Task Payload_resolution_fails_closed_without_an_attributable_audit_subject()
    {
        var harness = await Harness.CreateAsync(canResolve: true, auditSubject: "");

        var result = await harness.Reader.ReadAsync("wf", "outer", "value-1", ValueFormat.Snapshot, default);

        Assert.Equal(ActivityExecutionValuePayloadReadOutcome.Denied, result.Outcome);
        Assert.Null(result.Value);
        Assert.Empty(harness.Audit.Records);
    }

    [Theory]
    [InlineData(false, true, true, "value-1")]
    [InlineData(true, false, true, "value-1")]
    [InlineData(true, true, false, "value-1")]
    [InlineData(true, true, true, "missing")]
    public async Task Missing_or_hidden_workflow_projection_and_evidence_are_non_disclosing_not_found(
        bool saveWorkflow,
        bool canInspect,
        bool saveInspection,
        string evidenceId)
    {
        var harness = await Harness.CreateAsync(
            canResolve: true,
            saveWorkflow: saveWorkflow,
            canInspect: canInspect,
            saveInspection: saveInspection);

        var result = await harness.Reader.ReadAsync("wf", "outer", evidenceId, ValueFormat.Snapshot, default);

        Assert.Equal(ActivityExecutionValuePayloadReadOutcome.NotFound, result.Outcome);
        Assert.Null(result.Value);
        Assert.Empty(harness.Audit.Records);
    }

    [Theory]
    [InlineData(RuntimePayloadCaptureMode.Payload, false)]
    [InlineData(RuntimePayloadCaptureMode.MetadataOnly, true)]
    public async Task Capture_without_a_resolvable_payload_is_unavailable_and_audited(
        RuntimePayloadCaptureMode captureMode,
        bool includePayload)
    {
        var harness = await Harness.CreateAsync(
            canResolve: true,
            captureMode: captureMode,
            includePayload: includePayload);

        var result = await harness.Reader.ReadAsync("wf", "outer", "value-1", ValueFormat.Snapshot, default);

        Assert.Equal(ActivityExecutionValuePayloadReadOutcome.Unavailable, result.Outcome);
        Assert.Null(result.Value);
        Assert.Equal("unavailable", Assert.Single(harness.Audit.Records).Outcome);
    }

    [Fact]
    public async Task Cancellation_is_propagated_without_audit()
    {
        var harness = await Harness.CreateAsync(canResolve: true);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            harness.Reader.ReadAsync("wf", "outer", "value-1", ValueFormat.Snapshot, cancellation.Token).AsTask());

        Assert.Empty(harness.Audit.Records);
    }

    [Theory]
    [InlineData(true, RuntimePayloadCaptureMode.Payload, true)]
    [InlineData(false, RuntimePayloadCaptureMode.Payload, true)]
    [InlineData(true, RuntimePayloadCaptureMode.MetadataOnly, true)]
    public async Task Audit_failure_prevents_any_payload_resolution_outcome_from_returning(
        bool canResolve,
        RuntimePayloadCaptureMode captureMode,
        bool includePayload)
    {
        var failure = new InvalidOperationException("audit unavailable");
        var harness = await Harness.CreateAsync(
            canResolve,
            captureMode: captureMode,
            includePayload: includePayload,
            auditFailure: failure);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            harness.Reader.ReadAsync("wf", "outer", "value-1", ValueFormat.Snapshot, default).AsTask());

        Assert.Same(failure, exception);
        Assert.Empty(harness.Audit.Records);
    }

    [Fact]
    public async Task Plain_format_returns_a_complete_snapshot_as_its_value_and_audits_success()
    {
        var harness = await Harness.CreateAsync(
            canResolve: true,
            captureMode: RuntimePayloadCaptureMode.DiagnosticSnapshot,
            payload: DefaultDiagnosticSnapshotFactory.Capture(Json("{\"itemCount\":3,\"items\":[\"a\",\"b\",\"c\"]}")));

        var result = await harness.Reader.ReadAsync("wf", "outer", "value-1", ValueFormat.Plain, default);

        Assert.Equal(ActivityExecutionValuePayloadReadOutcome.Resolved, result.Outcome);
        Assert.Equal("{\"itemCount\":3,\"items\":[\"a\",\"b\",\"c\"]}", result.Value!.Payload.GetRawText());
        Assert.Equal("plain", result.Value.Format);
        Assert.Equal("DiagnosticSnapshot", result.Value.CaptureMode);
        Assert.Equal("resolved", Assert.Single(harness.Audit.Records).Outcome);
    }

    [Fact]
    public async Task Plain_format_refuses_an_incomplete_snapshot_and_audits_it_unavailable()
    {
        var harness = await Harness.CreateAsync(
            canResolve: true,
            captureMode: RuntimePayloadCaptureMode.DiagnosticSnapshot,
            payload: DefaultDiagnosticSnapshotFactory.Capture(new string('x', 300)));

        var result = await harness.Reader.ReadAsync("wf", "outer", "value-1", ValueFormat.Plain, default);

        Assert.Equal(ActivityExecutionValuePayloadReadOutcome.Incomplete, result.Outcome);
        Assert.Null(result.Value);
        Assert.Equal("unavailable", Assert.Single(harness.Audit.Records).Outcome);
    }

    [Fact]
    public async Task Snapshot_format_still_returns_the_tree_unchanged()
    {
        var tree = DefaultDiagnosticSnapshotFactory.Capture("hi");
        var harness = await Harness.CreateAsync(canResolve: true, captureMode: RuntimePayloadCaptureMode.DiagnosticSnapshot, payload: tree);

        var result = await harness.Reader.ReadAsync("wf", "outer", "value-1", ValueFormat.Snapshot, default);

        Assert.Equal(tree.GetRawText(), result.Value!.Payload.GetRawText());
        Assert.Null(result.Value.Format);
    }

    [Fact]
    public async Task Plain_format_returns_a_full_payload_capture_unchanged()
    {
        var harness = await Harness.CreateAsync(canResolve: true);

        var result = await harness.Reader.ReadAsync("wf", "outer", "value-1", ValueFormat.Plain, default);

        Assert.Equal(42, result.Value!.Payload.GetInt32());
        Assert.Null(result.Value.Format);
    }

    [Fact]
    public async Task Plain_format_keeps_the_denied_outcome_and_audit()
    {
        var harness = await Harness.CreateAsync(canResolve: false, captureMode: RuntimePayloadCaptureMode.DiagnosticSnapshot, payload: DefaultDiagnosticSnapshotFactory.Capture("hi"));

        var result = await harness.Reader.ReadAsync("wf", "outer", "value-1", ValueFormat.Plain, default);

        Assert.Equal(ActivityExecutionValuePayloadReadOutcome.Denied, result.Outcome);
        Assert.Equal("denied", Assert.Single(harness.Audit.Records).Outcome);
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private sealed record Harness(
        ActivityExecutionValuePayloadReader Reader,
        RecordingAuditSink Audit)
    {
        public static async ValueTask<Harness> CreateAsync(
            bool canResolve,
            string auditSubject = "subject-1",
            bool saveWorkflow = true,
            bool canInspect = true,
            bool saveInspection = true,
            RuntimePayloadCaptureMode captureMode = RuntimePayloadCaptureMode.Payload,
            bool includePayload = true,
            Exception? auditFailure = null,
            IActivityInspectionContextAsync? authorization = null,
            JsonElement? payload = null)
        {
            var workflows = new InMemoryWorkflowExecutionStateStore();
            var inspections = new InMemoryActivityExecutionInspectionStore();
            if (saveWorkflow)
            {
                await workflows.SaveAsync(new(
                    "wf",
                    new("artifact", "definition", "version", "1", "hash"),
                    WorkflowExecutionStatus.Completed,
                    null,
                    DateTimeOffset.UnixEpoch,
                    DateTimeOffset.UnixEpoch,
                    DateTimeOffset.UnixEpoch,
                    DateTimeOffset.UnixEpoch,
                    null,
                    null,
                    "tenant-a",
                    new Dictionary<string, string>()));
            }
            var projection = ActivityExecutionInspectionProjectionTests.Projection(
                "outer",
                "outer",
                null,
                1,
                ActivityExecutionStatus.Completed,
                boundary: true) with
            {
                ValueSnapshots =
                [
                    new(
                        "result",
                        ActivityExecutionInspectionValueSubject.ActivityOutput,
                        captureMode,
                        null,
                        DateTimeOffset.UnixEpoch,
                        includePayload ? payload ?? JsonSerializer.SerializeToElement(42) : null,
                        "captured",
                        false,
                        new Dictionary<string, string>(),
                        EvidenceId: "value-1")
                ]
            };
            if (saveInspection)
                await inspections.SaveAsync(projection);
            var audit = new RecordingAuditSink(auditFailure);
            var reader = new ActivityExecutionValuePayloadReader(
                workflows,
                inspections,
                authorization ?? new Authorization(canResolve, auditSubject, canInspect),
                audit,
                TimeProvider.System);
            return new(reader, audit);
        }
    }

    private sealed class Authorization(
        bool canResolve,
        string auditSubject,
        bool canInspect) : IActivityInspectionContextAsync
    {
        public string TenantScope => "tenant:tenant-a";
        public string AuthorizationProfile => $"resolve:{canResolve}";
        public string AuditSubject => auditSubject;
        public string RequestCorrelationId => "request-1";
        public ValueTask<string> GetAuthorizationProfileAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(AuthorizationProfile);
        public ValueTask<bool> CanInspectStructureAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default) => ValueTask.FromResult(canInspect);
        public ValueTask<bool> CanInspectSensitiveValuesAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default) => ValueTask.FromResult(true);
        public ValueTask<bool> CanResolveSensitiveValuePayloadsAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default) => ValueTask.FromResult(canResolve);
    }

    private sealed class ChangingSubjectAuthorization(params string[] auditSubjects)
        : IActivityInspectionContextAsync
    {
        public int AuditSubjectReads { get; private set; }
        public string TenantScope => "tenant:tenant-a";
        public string AuthorizationProfile => "resolve:true";
        public string AuditSubject
        {
            get
            {
                var index = AuditSubjectReads++;
                return auditSubjects[Math.Min(index, auditSubjects.Length - 1)];
            }
        }
        public string RequestCorrelationId => "request-1";
        public ValueTask<string> GetAuthorizationProfileAsync(CancellationToken cancellationToken = default) => ValueTask.FromResult(AuthorizationProfile);
        public ValueTask<bool> CanInspectStructureAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default) => ValueTask.FromResult(true);
        public ValueTask<bool> CanInspectSensitiveValuesAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default) => ValueTask.FromResult(true);
        public ValueTask<bool> CanResolveSensitiveValuePayloadsAsync(WorkflowExecutionState workflowExecution, CancellationToken cancellationToken = default) => ValueTask.FromResult(true);
    }

    private sealed class RecordingAuditSink(Exception? failure) : IActivityExecutionValuePayloadAuditSink
    {
        public List<ActivityExecutionValuePayloadAuditRecord> Records { get; } = [];

        public ValueTask RecordAsync(
            ActivityExecutionValuePayloadAuditRecord record,
            CancellationToken cancellationToken = default)
        {
            if (failure is not null)
                return ValueTask.FromException(failure);
            Records.Add(record);
            return ValueTask.CompletedTask;
        }
    }
}
