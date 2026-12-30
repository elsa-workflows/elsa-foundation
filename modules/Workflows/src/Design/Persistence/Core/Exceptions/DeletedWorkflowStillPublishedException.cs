namespace Elsa.Workflows.Design.Persistence.Core.Exceptions;

/// <summary>Thrown when workflow definitions were deleted, but unpublishing them failed, so their triggers can still start them.</summary>
public sealed class DeletedWorkflowStillPublishedException(IReadOnlyCollection<string> definitionIds, Exception reason)
    : Exception(
        $"The deletion is done, but unpublishing failed for {string.Join(", ", definitionIds.Select(id => $"'{id}'"))}, so new runs can still start. " +
        $"Restore and delete again to retry. The server also retries when it restarts. {reason.Message}", reason)
{
    public IReadOnlyCollection<string> DefinitionIds { get; } = definitionIds;
}
