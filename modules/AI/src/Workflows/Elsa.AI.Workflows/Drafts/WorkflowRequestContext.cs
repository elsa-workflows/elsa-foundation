using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Elsa.AI.Core.Context;

namespace Elsa.AI.Workflows.Drafts;

/// <summary>What the user asked for on a workflow page, such as explaining a workflow. It never identifies an open draft.</summary>
internal static class WorkflowRequestContext
{
    public const string ContentType = "workflow.request";

    /// <summary>Takes over only the bounded fields of what the client sent.</summary>
    public static bool TryAdmit(AssistantContextAttachment caller, [NotNullWhen(true)] out AssistantContextAttachment? admitted)
    {
        admitted = null;
        if (caller.Content is not { } content) return false;
        var kind = WorkflowAssistantSnapshot.Text(content, "requestKind");
        var reference = WorkflowAssistantSnapshot.Text(content, "referenceId");
        if (caller.ModuleId != WorkflowAssistantSnapshot.ModuleId || string.IsNullOrWhiteSpace(caller.Id) || caller.Id.Length > 256 || content.ValueKind != JsonValueKind.Object ||
            content.GetRawText().Length > 16384 || string.IsNullOrWhiteSpace(kind) || kind.Length > 80 || reference is null || reference.Length > 256)
            return false;
        static string? Field(JsonElement body, string name, int limit)
        {
            var value = WorkflowAssistantSnapshot.Text(body, name);
            return value?[..Math.Min(value.Length, limit)];
        }
        var data = JsonSerializer.SerializeToElement(new
        {
            requestKind = kind, referenceId = reference, intent = Field(content, "intent", 2000), name = Field(content, "name", 256),
            description = Field(content, "description", 2000), rootActivityVersionId = Field(content, "rootActivityVersionId", 256)
        }, Elsa.Serialization.Core.JsonBaseline.Options);
        admitted = new($"workflow:request:{caller.Id}", ContentType, reference, "Workflow request context", ContentType,
            caller.Sensitivity.AsAdmitted(), "request", "Module-admitted workflow request and reference metadata; this does not identify live working state.", data,
            new Dictionary<string, string>())
        { ModuleId = WorkflowAssistantSnapshot.ModuleId, SchemaVersion = "1", Origin = AssistantContextOrigin.ClientSnapshot, Target = null, Client = null, AssistantScopes = [] };
        return true;
    }
}
