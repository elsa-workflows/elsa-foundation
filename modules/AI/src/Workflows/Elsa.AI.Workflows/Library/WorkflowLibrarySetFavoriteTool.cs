using System.Text.Json;
using Elsa.AI.Core;
using Elsa.AI.Core.Tools;
using Elsa.Workflows.Design.Core.Contracts;
using Elsa.Workflows.Design.Core.Models;

namespace Elsa.AI.Workflows.Library;

/// <summary>Sets or clears the actor's favorite on visible workflows: an idempotent set, reported per workflow.</summary>
internal sealed class WorkflowLibrarySetFavoriteTool(IEnumerable<IWorkflowLibraryCommands>? commands = null) : WorkflowLibraryServerTool(commands)
{
    public const string ToolName = "workflow_library_set_favorite";
    internal static readonly AssistantToolDescriptor Contract = Describe(ToolName, "Favorite workflows",
        "Proposes a reviewed favorite change (an idempotent set) for visible workflows in the library. Reports one outcome per workflow.",
        """{"type":"object","required":["definitionIds","favorite"],"properties":{"definitionIds":{"type":"array","minItems":1,"maxItems":50,"items":{"type":"string","maxLength":128}},"favorite":{"type":"boolean"}},"additionalProperties":false}""",
        "workflows/design:read");

    public override AssistantToolDescriptor Descriptor => Contract;

    protected override Task<AssistantResult<AssistantToolPreparation>> PrepareCoreAsync(IWorkflowLibraryCommands library, WorkflowLibraryActor actor,
        WorkflowLibraryPermissionFlags permissions, WorkflowLibraryContext.Admitted list, JsonElement arguments, CancellationToken cancellationToken)
    {
        if (!Only(arguments, "definitionIds", "favorite") || Targets(arguments, list) is not { } ids
            || !arguments.TryGetProperty("favorite", out var favorite) || favorite.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            return Task.FromResult(Failure("assistant.workflow.library_arguments_invalid", "Name visible workflows and favorite true or false; nothing was changed.", 400));
        var set = favorite.GetBoolean();
        return Task.FromResult(Prepared(list, ids.Select(id => $"{id}\0favorite\0{set}"), new { definitionIds = ids, favorite = set },
            new { kind = "favorite", status = "proposed", targets = ids.Select(id => new { definitionId = id }), favorite = set,
                summary = set ? "Mark the listed workflows as your favorites." : "Remove the listed workflows from your favorites." }));
    }

    protected override async Task<(string Status, string Summary, JsonElement Data, IReadOnlyList<WorkflowLibraryTargetOutcome> Targets)> ExecuteCoreAsync(
        IWorkflowLibraryCommands library, WorkflowLibraryActor actor, JsonElement arguments, CancellationToken cancellationToken)
    {
        var ids = arguments.GetProperty("definitionIds").EnumerateArray().Select(id => id.GetString()!).ToArray();
        var favorite = arguments.GetProperty("favorite").GetBoolean();
        var result = await library.SetFavoritesAsync(actor, ids, favorite, cancellationToken);
        var outcomes = result.Succeeded && result.Value is not null ? result.Value
            : ids.Select(id => new WorkflowLibraryTargetOutcome(id, result.Status, null, result.Message)).ToArray();
        var (status, targets) = Summarize(outcomes);
        var data = JsonSerializer.SerializeToElement(new { kind = "favorite", status, favorite, targets }, options: JsonOptions);
        return (status, Describe(status, outcomes.Count(outcome => outcome.Status == WorkflowLibraryCommandStatus.Applied), outcomes.Count, "applied the change"), data, outcomes);
    }
}
