using System.Text.Json;
using System.Text.Json.Nodes;
using Elsa.AI.Core;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Tools;
using Elsa.AI.Workflows.Drafts;

namespace Elsa.AI.Workflows.Library;

/// <summary>
/// A reviewed change to a library page's own working state (spec 1193 FR-020, FR-023, FR-025): prepared against one
/// admitted client context and its client binding, reviewed in every mode, applied only by that page, and confirmed by a
/// receipt that repeats exactly the approved change. Nothing is persisted; the page keeps the change revertible.
/// </summary>
internal abstract class WorkflowLibraryClientTool(IAssistantToolAuthorizer authorizer) : IAssistantTool, IAssistantClientTool, IAssistantToolAuthorization
{
    protected static readonly JsonSerializerOptions JsonOptions = WorkflowLibraryContext.JsonOptions;

    public abstract AssistantToolDescriptor Descriptor { get; }
    protected abstract string ContextKind { get; }
    protected abstract string ResultType { get; }
    /// <summary>The property of the receipt's data that must repeat the frozen change.</summary>
    protected abstract string ChangeProperty { get; }

    protected static AssistantToolDescriptor Describe(string name, string displayName, string description, string schema, string resultType, string rendererId) =>
        new(name, displayName, description, AssistantToolMutability.Mutating, AssistantRisk.ReviewRequired, schema, ["workflows/design:read"], ["/workflows"])
        {
            ModuleId = WorkflowLibraryContext.ModuleId, ContractVersion = "1", ExecutionLocation = AssistantExecutionLocation.ClientWorkingState,
            ResultType = resultType, ResultSchemaVersion = "1", ResultRendererId = rendererId, DisclosureSourceId = WorkflowLibraryContext.ContextSourceId
        };

    public ValueTask<AssistantPolicyDecision> AuthorizeAsync(string actorId, string tenantId, AssistantResourceTarget? target, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var type = WorkflowLibraryContext.ResourceTypeOf(ContextKind);
        return ValueTask.FromResult(target is null || target.ModuleId == WorkflowLibraryContext.ModuleId && target.ResourceType == type
            ? new AssistantPolicyDecision(true, [])
            : new AssistantPolicyDecision(false, [new("assistant.workflow.resource_required", "This tool changes only its own page's working state.")]));
    }

    public async Task<AssistantResult<AssistantToolPreparation>> PrepareAsync(AssistantToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var contexts = invocation.Context.Where(item => item.ContentType == ContextKind && item.Origin == AssistantContextOrigin.ClientSnapshot).ToArray();
        if (contexts.Length != 1 || !WorkflowLibraryContext.TryRead(contexts[0], out var page, out _))
            return Failure("assistant.workflow.page_context_required", "The page's admitted working state is required; nothing was changed.", 409);
        if (invocation.Client is not null && invocation.Client != page.Client)
            return Failure("assistant.workflow.client_mismatch", "The working state belongs to another page; nothing was changed.", 409);
        var host = await authorizer.AuthorizeAsync(Descriptor, invocation.ActorId, invocation.TenantId, page.Target, cancellationToken);
        if (!host.Allowed) return Failure("assistant.workflow.permission_denied", "Current workflow design read permission is required; nothing was changed.", 403);
        JsonElement arguments;
        try { arguments = JsonSerializer.SerializeToElement(invocation.Arguments, JsonOptions); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or JsonException)
        { return Failure("assistant.workflow.page_arguments_invalid", "The arguments must be JSON; nothing was changed.", 400); }
        var (change, preview, failure) = await FreezeAsync(page, arguments, cancellationToken);
        if (failure is not null) return failure;
        return AssistantResult<AssistantToolPreparation>.Success(new(page.Target, JsonSerializer.SerializeToElement(new { baseRevision = page.Target.Revision, change }, JsonOptions),
            AssistantRisk.ReviewRequired, new(ResultType, "1", JsonSerializer.SerializeToElement(preview, JsonOptions)), RequiresApproval: true) { Client = page.Client });
    }

    /// <summary>The validated, frozen change and its review preview, or the refusal naming what is wrong.</summary>
    protected abstract Task<(JsonObject? Change, object? Preview, AssistantResult<AssistantToolPreparation>? Failure)> FreezeAsync(WorkflowLibraryContext.Admitted page,
        JsonElement arguments, CancellationToken cancellationToken);

    public Task<AssistantResult<AssistantToolResult>> ExecuteAsync(AssistantPreparedToolInvocation invocation, CancellationToken cancellationToken = default)
        => Task.FromResult(AssistantResult<AssistantToolResult>.Failure("assistant.workflow.client_execution_required", "This change must be applied by the originating page.", 409));

    public Task<AssistantResult<AssistantToolResult>> CompleteAsync(AssistantPreparedToolInvocation invocation, AssistantClientAcknowledgement acknowledgement,
        CancellationToken cancellationToken = default)
    {
        var before = invocation.Target; var after = acknowledgement.After; var payload = acknowledgement.Result; var data = payload?.Data ?? default;
        var frozen = invocation.Arguments.TryGetProperty("change", out var change) ? change : default;
        if (acknowledgement.Outcome != AssistantClientOutcome.Applied || before is null || after is null || frozen.ValueKind != JsonValueKind.Object
            || before.ModuleId != WorkflowLibraryContext.ModuleId || before.ResourceType != WorkflowLibraryContext.ResourceTypeOf(ContextKind)
            || before.ModuleId != after.ModuleId || before.ResourceType != after.ResourceType || before.ResourceId != after.ResourceId
            || string.IsNullOrWhiteSpace(after.Revision) || after.Revision == before.Revision || after.Revision.Length > 256
            || invocation.Client != acknowledgement.Client || invocation.ApprovalDigest != acknowledgement.ApprovalDigest
            || payload is not { SchemaVersion: "1" } || payload.TypeId != ResultType || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("observed", out var observed) || observed.ValueKind != JsonValueKind.True
            || WorkflowAssistantSnapshot.Text(data, "revision") != after.Revision || WorkflowAssistantSnapshot.Text(data, "baseRevision") != before.Revision
            || !data.TryGetProperty(ChangeProperty, out var applied) || Canonical(applied) != Canonical(frozen)
            || WorkflowAssistantSnapshot.Text(data, "undoToken") is not { Length: > 0 and <= 256 } undoToken)
            return Task.FromResult(AssistantResult<AssistantToolResult>.Failure("assistant.workflow.observation_invalid",
                "The page did not confirm the exact approved change in its working state.", 409));
        // The admitted result repeats the server's frozen change, never the client's account of it.
        var admitted = new AssistantPayload(ResultType, "1", JsonSerializer.SerializeToElement(new Dictionary<string, object?>
        {
            ["revision"] = after.Revision, ["baseRevision"] = before.Revision, [ChangeProperty] = frozen, ["undoToken"] = undoToken, ["observed"] = true
        }, JsonOptions));
        var observedTarget = new AssistantResourceTarget(before.ModuleId, before.ResourceType, before.ResourceId, after.Revision);
        return Task.FromResult(AssistantResult<AssistantToolResult>.Success(new(invocation.ToolCallId, Descriptor.Name, true,
            "The originating page applied the approved change to its working state, where the user can revert it. Nothing was saved.", admitted)
        { Receipt = new(invocation.InvocationId, before, observedTarget, AssistantEffectScope.ClientWorkingState, admitted) }));
    }

    protected static AssistantResult<AssistantToolPreparation> Failure(string code, string message, int status) => AssistantResult<AssistantToolPreparation>.Failure(code, message, status);

    protected static bool Only(JsonElement value, params string[] names) =>
        value.ValueKind == JsonValueKind.Object && value.EnumerateObject().All(property => names.Contains(property.Name, StringComparer.Ordinal));

    private static string Canonical(JsonElement value) => JsonNode.Parse(value.GetRawText()) is { } node ? Sort(node).ToJsonString() : "null";

    private static JsonNode Sort(JsonNode node) => node switch
    {
        JsonObject obj => new JsonObject(obj.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => KeyValuePair.Create(pair.Key, pair.Value is null ? null : Sort(pair.Value.DeepClone())))),
        JsonArray array => new JsonArray(array.Select(item => item is null ? null : Sort(item.DeepClone())).ToArray()),
        _ => node.DeepClone()
    };
}
