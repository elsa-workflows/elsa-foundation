using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Elsa.AI.Core;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Tools;
using Elsa.AI.Workflows.Drafts;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;

namespace Elsa.AI.Workflows.Library;

/// <summary>
/// The workflow library's reviewed server writes (spec 1193 FR-021, FR-022, FR-025): each goes through
/// <see cref="IWorkflowLibraryCommands"/> under the library's native granular authority for the session's own actor and
/// tenant, returns <c>RequiresApproval</c> from preparation so review holds in every autonomy mode (full-auto included),
/// binds each target by its current organization revision where the library offers one, and reports one outcome per target.
/// A result where only some targets changed is reported as partial, never as applied. Deletion is never offered.
/// </summary>
internal abstract class WorkflowLibraryServerTool(IEnumerable<IWorkflowLibraryCommands>? commands) : IAssistantTool, IAssistantToolAuthorization
{
    internal const string ResultType = "workflows.library-result";
    internal const string RendererId = "assistant.workflows.library-result";
    /// <summary>A target the change never reached because an earlier step of it (a tag creation) failed.</summary>
    internal const string NotApplied = "not-applied";
    protected static readonly JsonSerializerOptions JsonOptions = WorkflowLibraryContext.JsonOptions;

    public abstract AssistantToolDescriptor Descriptor { get; }

    /// <summary>A descriptor of this family: mutating, reviewed, server-executed, disclosed by the library context source.</summary>
    protected static AssistantToolDescriptor Describe(string name, string displayName, string description, string schema, string permission) =>
        new(name, displayName, description, AssistantToolMutability.Mutating, AssistantRisk.ReviewRequired, schema, [permission], ["/workflows"])
        {
            ModuleId = WorkflowLibraryContext.ModuleId, ContractVersion = "1", ExecutionLocation = AssistantExecutionLocation.Server,
            ResultType = ResultType, ResultSchemaVersion = "1", ResultRendererId = RendererId, DisclosureSourceId = WorkflowLibraryContext.ContextSourceId
        };

    // The host decides the route permission; the library commands make every granular decision at preparation and again
    // at execution. With no (or several) installed commands the tool is unavailable, never a guess.
    public ValueTask<AssistantPolicyDecision> AuthorizeAsync(string actorId, string tenantId, AssistantResourceTarget? target, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (WorkflowLibraryContext.Commands(commands, out var reason) is null)
            return ValueTask.FromResult(new AssistantPolicyDecision(false, [new("assistant.workflow.library_unavailable", reason!) { OwnerUnavailable = true }]));
        if (target is not null && target is not { ModuleId: WorkflowLibraryContext.ModuleId, ResourceType: WorkflowLibraryContext.LibraryResourceType })
            return ValueTask.FromResult(new AssistantPolicyDecision(false, [new("assistant.workflow.resource_required", "The workflow library list is this tool's only target.")]));
        return ValueTask.FromResult(new AssistantPolicyDecision(true, []));
    }

    public async Task<AssistantResult<AssistantToolPreparation>> PrepareAsync(AssistantToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        if (WorkflowLibraryContext.Commands(commands, out var reason) is not { } library)
            return Failure("assistant.workflow.library_unavailable", reason!, 503);
        var contexts = invocation.Context.Where(item => item.ContentType == WorkflowLibraryContext.LibraryKind && item.Origin == AssistantContextOrigin.ClientSnapshot).ToArray();
        if (contexts.Length != 1 || !WorkflowLibraryContext.TryRead(contexts[0], out var list, out _))
            return Failure("assistant.workflow.library_context_required", "One admitted workflow library list is required; nothing was changed.", 409);
        if (invocation.Client is not null && invocation.Client != list.Client)
            return Failure("assistant.workflow.client_mismatch", "The library list belongs to another page; nothing was changed.", 409);
        var actor = new WorkflowLibraryActor(invocation.ActorId, invocation.TenantId);
        // The library's own current answer, never the list's copy: organization disabled is unavailable with its reason.
        var permissions = await library.GetPermissionsAsync(actor, cancellationToken);
        if (!permissions.Succeeded || permissions.Value is null) return Outcome(permissions.Status, permissions.Message);
        JsonElement arguments;
        try { arguments = JsonSerializer.SerializeToElement(invocation.Arguments, JsonOptions); }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or JsonException)
        { return Failure("assistant.workflow.library_arguments_invalid", "The arguments must be JSON; nothing was changed.", 400); }
        return await PrepareCoreAsync(library, actor, permissions.Value, list, arguments, cancellationToken);
    }

    public async Task<AssistantResult<AssistantToolResult>> ExecuteAsync(AssistantPreparedToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        if (WorkflowLibraryContext.Commands(commands, out var reason) is not { } library)
            return AssistantResult<AssistantToolResult>.Failure("assistant.workflow.library_unavailable", reason!, 503);
        if (invocation.Target is not { ModuleId: WorkflowLibraryContext.ModuleId, ResourceType: WorkflowLibraryContext.LibraryResourceType } target)
            return AssistantResult<AssistantToolResult>.Failure("assistant.workflow.prepared_invalid", "The prepared library change is invalid; nothing was changed.", 409);
        var (status, summary, data, targets) = await ExecuteCoreAsync(library, new(invocation.ActorId, invocation.TenantId), invocation.Arguments, cancellationToken);
        if (status == "refused")
            return AssistantResult<AssistantToolResult>.Failure("assistant.workflow.library_refused", summary, 409);
        var payload = new AssistantPayload(ResultType, "1", data);
        var after = new AssistantResourceTarget(target.ModuleId, target.ResourceType, target.ResourceId, Digest(targets));
        return AssistantResult<AssistantToolResult>.Success(new(invocation.ToolCallId, Descriptor.Name, true, summary, payload)
        { Receipt = new(invocation.InvocationId, target, after, AssistantEffectScope.ServerPersisted, payload) });
    }

    protected abstract Task<AssistantResult<AssistantToolPreparation>> PrepareCoreAsync(IWorkflowLibraryCommands library, WorkflowLibraryActor actor,
        WorkflowLibraryPermissionFlags permissions, WorkflowLibraryContext.Admitted list, JsonElement arguments, CancellationToken cancellationToken);

    /// <summary>Runs the frozen change: <c>refused</c> when nothing changed, otherwise <c>applied</c> or <c>partial</c> with per-target outcomes.</summary>
    protected abstract Task<(string Status, string Summary, JsonElement Data, IReadOnlyList<WorkflowLibraryTargetOutcome> Targets)> ExecuteCoreAsync(
        IWorkflowLibraryCommands library, WorkflowLibraryActor actor, JsonElement arguments, CancellationToken cancellationToken);

    /// <summary>A reviewed preparation in every mode, bound to the library target whose revision digests the bound target revisions.</summary>
    protected AssistantResult<AssistantToolPreparation> Prepared(WorkflowLibraryContext.Admitted list, IEnumerable<string> boundRevisions, object frozen, object preview) =>
        AssistantResult<AssistantToolPreparation>.Success(new(
            new(WorkflowLibraryContext.ModuleId, WorkflowLibraryContext.LibraryResourceType, "library", Digest(boundRevisions)),
            JsonSerializer.SerializeToElement(frozen, JsonOptions), AssistantRisk.ReviewRequired,
            new(ResultType, "1", JsonSerializer.SerializeToElement(preview, JsonOptions)), RequiresApproval: true) { Client = list.Client });

    /// <summary>The definitions the change targets: explicit, distinct, and each a row the user sees in the admitted list.</summary>
    protected static string[]? Targets(JsonElement arguments, WorkflowLibraryContext.Admitted list, int limit = 50)
    {
        if (!arguments.TryGetProperty("definitionIds", out var ids) || ids.ValueKind != JsonValueKind.Array || ids.GetArrayLength() is < 1 || ids.GetArrayLength() > limit)
            return null;
        var visible = list.Content.GetProperty("items").EnumerateArray().Select(item => WorkflowAssistantSnapshot.Text(item, "id")).ToHashSet(StringComparer.Ordinal);
        var result = ids.EnumerateArray().Select(WorkflowAssistantSnapshot.String).ToArray();
        return result.Any(id => id is null || !visible.Contains(id)) || result.Distinct(StringComparer.Ordinal).Count() != result.Length ? null : result!;
    }

    protected static bool Only(JsonElement value, params string[] names) =>
        value.ValueKind == JsonValueKind.Object && value.EnumerateObject().All(property => names.Contains(property.Name, StringComparer.Ordinal));

    protected static string NewKey(string kind) => $"assistant-{kind}-{Guid.NewGuid():N}";

    /// <summary>The per-target outcomes as data and the overall status: applied only when every target applied.</summary>
    protected static (string Status, object Targets) Summarize(IReadOnlyList<WorkflowLibraryTargetOutcome> outcomes) =>
        (outcomes.All(outcome => outcome.Status == WorkflowLibraryCommandStatus.Applied) ? "applied"
            : outcomes.Any(outcome => outcome.Status == WorkflowLibraryCommandStatus.Applied) ? "partial" : "refused",
         outcomes.Select(outcome => new { outcome.DefinitionId, outcome.Status, outcome.Revision, outcome.Message }).ToArray());

    protected static string Describe(string status, int applied, int total, string action) => status switch
    {
        "applied" => $"The workflow library {action} for all {total} workflow(s) and reread the result.",
        "partial" => $"The workflow library {action} for {applied} of {total} workflow(s) only; the others were not changed. This is not a complete change.",
        _ => $"The workflow library changed nothing: no workflow could be {action.Replace("applied the change", "changed")}."
    };

    protected static AssistantResult<AssistantToolPreparation> Failure(string code, string message, int status) =>
        AssistantResult<AssistantToolPreparation>.Failure(code, message, status);

    /// <summary>A library refusal at preparation, with the library's own cause-free message and the matching status.</summary>
    protected static AssistantResult<AssistantToolPreparation> Outcome(string status, string? message) => status switch
    {
        WorkflowLibraryCommandStatus.Unavailable => Failure("assistant.workflow.library_unavailable", message ?? "Workflow organization is unavailable.", 503),
        WorkflowLibraryCommandStatus.Unsupported => Failure("assistant.workflow.library_unsupported", message ?? "This library backend does not support the change.", 501),
        WorkflowLibraryCommandStatus.Denied => Failure("assistant.workflow.permission_denied", message ?? "The workflow library withholds this change.", 403),
        WorkflowLibraryCommandStatus.NotFound => Failure("assistant.workflow.library_not_found", message ?? "A workflow library item is unavailable.", 404),
        WorkflowLibraryCommandStatus.Conflict => Failure("assistant.workflow.library_conflict", message ?? "The workflow library changed; reload it.", 409),
        _ => Failure("assistant.workflow.library_invalid", message ?? "The workflow library refused the change.", 400)
    };

    protected static string Digest(IEnumerable<string?> revisions) =>
        "sha256:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", revisions.Select(item => item ?? ""))))).ToLowerInvariant();

    protected static string Digest(IEnumerable<WorkflowLibraryTargetOutcome> outcomes) =>
        Digest(outcomes.Select(outcome => $"{outcome.DefinitionId}\0{outcome.Status}\0{outcome.Revision}"));
}
