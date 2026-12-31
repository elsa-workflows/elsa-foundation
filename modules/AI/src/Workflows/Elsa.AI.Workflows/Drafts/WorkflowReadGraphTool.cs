using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.AI.Core;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Tools;
using Elsa.Workflows.Design.Core.Contracts;

namespace Elsa.AI.Workflows.Drafts;

/// <summary>
/// Reads the admitted working-state snapshot without claiming a durable resource read: the activities with their scope-path
/// addresses, connections, positions, the designer's current diagnostics, graph activity references by definition and
/// version, and the selected activity's bounded property context, all at the snapshot's revision.
/// </summary>
internal sealed class WorkflowReadGraphTool(IEnumerable<IWorkflowDefinitionAuthorizer>? resourceAuthorizers = null) : IAssistantTool, IAssistantToolAuthorization
{
    public const string ToolName = "workflow_read_graph";
    internal static AssistantToolDescriptor Contract { get; } = new(ToolName, "Read open workflow graph",
        "Returns the open workflow's admitted working state at its revision: activity identities with their scope paths through nested containers, " +
        "connections, positions, the designer's current validation diagnostics, graph activities by definition and version (never their bodies), and the " +
        "selected activity's declared properties with expression types and bounded content. Credential values are never included.",
        AssistantToolMutability.ReadOnly, AssistantRisk.ReadOnly, """{"type":"object","properties":{},"additionalProperties":false}""",
        ["workflows/design:read"], ["/workflows"])
    {
        ModuleId = WorkflowAssistantSnapshot.ModuleId, ResultType = "workflows.graph", ResultSchemaVersion = "1",
        DisclosureSourceId = WorkflowDraftContextProvider.SourceId
    };

    public AssistantToolDescriptor Descriptor => Contract;

    public ValueTask<AssistantPolicyDecision> AuthorizeAsync(string actorId, string tenantId, AssistantResourceTarget? target,
        CancellationToken cancellationToken = default)
        => WorkflowResourceAuthority.AuthorizeAsync(resourceAuthorizers, actorId, tenantId, target, false, cancellationToken);

    public Task<AssistantResult<AssistantToolPreparation>> PrepareAsync(AssistantToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var attachments = invocation.Context.Where(item => item.ContentType == "workflow.definition" && item.Origin == AssistantContextOrigin.ClientSnapshot).ToArray();
        if (invocation.Arguments.Count != 0 || attachments.Length != 1 || !WorkflowAssistantSnapshot.TryRead(attachments[0], out var snapshot, out _))
            return Task.FromResult(AssistantResult<AssistantToolPreparation>.Failure("assistant.workflow.snapshot_required", "One admitted workflow snapshot and no arguments are required.", 409));
        var content = Result(snapshot!);
        return Task.FromResult(AssistantResult<AssistantToolPreparation>.Success(new(snapshot.Target, content, AssistantRisk.ReadOnly,
            new("workflows.graph", "1", content), RequiresApproval: false)));
    }

    /// <summary>
    /// The snapshot plus each activity's scope-path address (FR-014), when the editor disclosed its structure. The addresses
    /// are bounded; <c>addressesTruncated</c> says when some were left out.
    /// </summary>
    private static JsonElement Result(WorkflowAssistantSnapshot snapshot)
    {
        if (snapshot.Structure is null || snapshot.Structure.Count == 0) return snapshot.Content;
        var body = JsonNode.Parse(snapshot.Content.GetRawText())!.AsObject();
        var (addresses, truncated) = WorkflowAssistantExplainContext.Addresses(snapshot.Graph.Activities.Select(item => item.Id).ToArray(), snapshot.Structure);
        body["addresses"] = JsonSerializer.SerializeToNode(addresses, JsonOptions);
        body["addressesTruncated"] = truncated;
        return JsonSerializer.SerializeToElement(body, JsonOptions);
    }

    private static readonly JsonSerializerOptions JsonOptions = new(Elsa.Serialization.Core.JsonBaseline.Options);

    public Task<AssistantResult<AssistantToolResult>> ExecuteAsync(AssistantPreparedToolInvocation invocation, CancellationToken cancellationToken = default)
        => Task.FromResult(AssistantResult<AssistantToolResult>.Success(new(invocation.ToolCallId, Descriptor.Name, true,
            "Read the admitted workflow working-state snapshot; no resource was changed.", new("workflows.graph", "1", invocation.Arguments))));
}
