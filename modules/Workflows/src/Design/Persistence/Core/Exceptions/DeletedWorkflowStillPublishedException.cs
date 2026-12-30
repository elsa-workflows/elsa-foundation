namespace Elsa.Workflows.Design.Persistence.Core.Exceptions;

/// <summary>Thrown when workflow definitions were deleted, but unpublishing them failed, so their triggers can still start them.</summary>
/// <param name="failures">Why each definition stays in service, by definition id. For the log: the message goes to the user without it.</param>
public sealed class DeletedWorkflowStillPublishedException(IReadOnlyDictionary<string, Exception> failures)
    : Exception(
        $"{(failures.Count == 1 ? "A deleted workflow is" : $"{failures.Count} deleted workflows are")} still published, because unpublishing failed. " +
        "New runs can still start. To try again, restore and delete again.",
        new AggregateException(failures.Select(failure => new InvalidOperationException($"Workflow definition '{failure.Key}' could not be unpublished.", failure.Value))))
{
    public IReadOnlyCollection<string> DefinitionIds { get; } = failures.Keys.ToArray();
}
