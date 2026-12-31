using System.Text.Json;
using Elsa.AI.Core;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Tools;
using Elsa.AI.Workflows.Drafts;
using Elsa.Workflows.Design.Core.Contracts;

namespace Elsa.AI.Workflows.Editing;

/// <summary>Prepares one exact, reviewed change to the owning browser's unsaved workflow layout.</summary>
internal sealed class WorkflowSetDesignerPositionTool(IAssistantToolAuthorizer authorizer,
    IEnumerable<IWorkflowDefinitionAuthorizer>? resourceAuthorizers = null) : IAssistantTool, IAssistantClientTool, IAssistantToolAuthorization
{
    public const string ToolName = "workflow_set_designer_position";
    public const string ResultType = "workflows.layout-change";
    private static readonly JsonSerializerOptions JsonOptions = new(Elsa.Serialization.Core.JsonBaseline.Options);
    // Static so the context source can report the same host decision the engine applies to this tool's advertisement.
    internal static AssistantToolDescriptor Contract { get; } = new(ToolName, "Set activity position",
        "Proposes a reviewed position change for an existing activity in the exact open workflow working state. Does not save or publish.",
        AssistantToolMutability.Mutating, AssistantRisk.ReviewRequired,
        """{"type":"object","required":["activityId","x","y"],"properties":{"activityId":{"type":"string"},"x":{"type":"number"},"y":{"type":"number"}},"additionalProperties":false}""",
        ["workflows/design:manage"], ["/workflows"])
    {
        ModuleId = WorkflowAssistantSnapshot.ModuleId, ContractVersion = "1", ExecutionLocation = AssistantExecutionLocation.ClientWorkingState,
        ResultType = ResultType, ResultSchemaVersion = "1", ResultRendererId = "workflows.assistant.layout-result",
        DisclosureSourceId = WorkflowDraftContextProvider.SourceId
    };

    public AssistantToolDescriptor Descriptor => Contract;

    public ValueTask<AssistantPolicyDecision> AuthorizeAsync(string actorId, string tenantId, AssistantResourceTarget? target,
        CancellationToken cancellationToken = default)
        => WorkflowResourceAuthority.AuthorizeAsync(resourceAuthorizers, actorId, tenantId, target, true, cancellationToken);

    public async Task<AssistantResult<AssistantToolPreparation>> PrepareAsync(AssistantToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var attachments = invocation.Context.Where(item => item.ContentType == "workflow.definition" && item.Origin == AssistantContextOrigin.ClientSnapshot).ToArray();
        if (attachments.Length != 1 || !WorkflowAssistantSnapshot.TryRead(attachments[0], out var snapshot, out _))
            return AssistantResult<AssistantToolPreparation>.Failure("assistant.workflow.snapshot_required", "One admitted workflow working-state snapshot is required.", 409);
        if (invocation.Client is not null && invocation.Client != snapshot!.Client)
            return AssistantResult<AssistantToolPreparation>.Failure("assistant.workflow.client_mismatch", "The workflow belongs to another editor generation.", 409);
        JsonElement arguments;
        try { arguments = JsonSerializer.SerializeToElement(invocation.Arguments, JsonOptions); }
        catch (ArgumentException) { return AssistantResult<AssistantToolPreparation>.Failure("assistant.workflow.invalid_position", "The coordinates must be finite JSON numbers."); }
        var activityId = WorkflowAssistantSnapshot.Text(arguments, "activityId");
        if (arguments.EnumerateObject().Count() != 3 || !snapshot.Graph.Activities.Any(node => node.Id == activityId) ||
            !WorkflowAssistantSnapshot.Number(arguments, "x", out var x) || !WorkflowAssistantSnapshot.Number(arguments, "y", out var y))
            return AssistantResult<AssistantToolPreparation>.Failure("assistant.workflow.invalid_position", "The layout change requires an existing activity and finite x/y coordinates.");
        var authorization = await authorizer.AuthorizeAsync(Descriptor, invocation.ActorId, invocation.TenantId, snapshot.Target, cancellationToken);
        if (!authorization.Allowed)
            return AssistantResult<AssistantToolPreparation>.Failure("assistant.workflow.permission_denied", "Current workflow design permission is required.", 403);
        var frozen = JsonSerializer.SerializeToElement(new { activityId, x, y }, JsonOptions);
        var preview = new AssistantPayload(ResultType, "1", JsonSerializer.SerializeToElement(new
        {
            activityId, x, y, revision = snapshot.Target.Revision, draftId = snapshot.DraftId,
            summary = "Move this existing activity in the unsaved workflow layout. Saving and publishing remain explicit."
        }, JsonOptions));
        return AssistantResult<AssistantToolPreparation>.Success(new(snapshot.Target, frozen, AssistantRisk.ReviewRequired, preview, RequiresApproval: true)
        { Client = snapshot.Client });
    }

    public Task<AssistantResult<AssistantToolResult>> ExecuteAsync(AssistantPreparedToolInvocation invocation, CancellationToken cancellationToken = default)
        => Task.FromResult(AssistantResult<AssistantToolResult>.Failure("assistant.workflow.client_execution_required", "This layout change must be applied by the originating workflow editor.", 409));

    public Task<AssistantResult<AssistantToolResult>> CompleteAsync(AssistantPreparedToolInvocation invocation, AssistantClientAcknowledgement acknowledgement,
        CancellationToken cancellationToken = default)
    {
        var before = invocation.Target;
        var after = acknowledgement.After;
        var payload = acknowledgement.Result;
        var args = invocation.Arguments;
        var data = payload?.Data ?? default;
        if (acknowledgement.Outcome != AssistantClientOutcome.Applied || before is null || after is null ||
            before.ModuleId != WorkflowAssistantSnapshot.ModuleId || before.ResourceType != WorkflowAssistantSnapshot.ResourceType ||
            before.ModuleId != after.ModuleId || before.ResourceType != after.ResourceType || before.ResourceId != after.ResourceId ||
            string.IsNullOrWhiteSpace(after.Revision) || after.Revision == before.Revision || after.Revision.Length > 256 ||
            invocation.Client != acknowledgement.Client || invocation.ApprovalDigest != acknowledgement.ApprovalDigest ||
            payload is not { TypeId: ResultType, SchemaVersion: "1" } || data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("observed", out var observed) || observed.ValueKind != JsonValueKind.True ||
            WorkflowAssistantSnapshot.Text(data, "activityId") != WorkflowAssistantSnapshot.Text(args, "activityId") ||
            WorkflowAssistantSnapshot.Text(data, "revision") != after.Revision ||
            !WorkflowAssistantSnapshot.Number(args, "x", out var expectedX) || !WorkflowAssistantSnapshot.Number(args, "y", out var expectedY) ||
            !WorkflowAssistantSnapshot.Number(data, "x", out var x) || !WorkflowAssistantSnapshot.Number(data, "y", out var y) || x != expectedX || y != expectedY ||
            WorkflowAssistantSnapshot.Text(data, "undoToken") is not { Length: > 0 and <= 256 } undoToken)
            return Task.FromResult(AssistantResult<AssistantToolResult>.Failure("assistant.workflow.observation_invalid", "The editor did not confirm the exact approved local layout change.", 409));
        var admitted = new AssistantPayload(ResultType, "1", JsonSerializer.SerializeToElement(new
        {
            activityId = WorkflowAssistantSnapshot.Text(args, "activityId"), x, y, revision = after.Revision, undoToken, observed = true
        }, JsonOptions));
        var observedTarget = new AssistantResourceTarget(before.ModuleId, before.ResourceType, before.ResourceId, after.Revision);
        return Task.FromResult(AssistantResult<AssistantToolResult>.Success(new(invocation.ToolCallId, Descriptor.Name, true,
            "The owning workflow editor observed the layout change in unsaved working state. The workflow has not been saved or published.", admitted)
        { Receipt = new(invocation.InvocationId, before, observedTarget, AssistantEffectScope.ClientWorkingState, admitted) }));
    }
}
