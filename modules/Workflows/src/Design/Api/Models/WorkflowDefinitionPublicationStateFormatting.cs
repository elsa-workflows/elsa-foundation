using Elsa.Workflows.Design.Persistence.Core.Contracts;
using Elsa.Workflows.Design.Persistence.Core.Models;

namespace Elsa.Workflows.Design.Api.Models;

/// <summary>Wire strings for <see cref="WorkflowDefinitionView.PublicationState"/>.</summary>
internal static class WorkflowDefinitionPublicationStateFormatting
{
    public const string Draft = "draft";
    public const string Published = "published";
    public const string Retracted = "retracted";
    public const string Retired = "retired";

    public static string ToWire(WorkflowDefinitionPublicationState state) => state switch
    {
        WorkflowDefinitionPublicationState.Published => Published,
        WorkflowDefinitionPublicationState.Retracted => Retracted,
        WorkflowDefinitionPublicationState.Retired => Retired,
        _ => Draft
    };

    public static WorkflowDefinitionView WithPublicationState(
        this WorkflowDefinitionView view,
        IReadOnlyDictionary<string, WorkflowDefinitionPublicationSummary>? summaries,
        IReadOnlyDictionary<string, WorkflowDefinitionVersionProjection>? versionsById)
    {
        if (summaries is null || !summaries.TryGetValue(view.Id, out var summary))
            return view;
        var publishedVersion = summary.PublishedVersionId is { } versionId
            ? versionsById?.GetValueOrDefault(versionId)
            : null;
        return view with
        {
            PublicationState = ToWire(summary.State),
            PublishedVersionId = summary.PublishedVersionId,
            PublishedVersion = publishedVersion?.Version,
            HasUnpublishedChanges = publishedVersion is null || view.DraftId is null ? null : !publishedVersion.EqualsDraft
        };
    }
}
