namespace Elsa.Workflows.Publishing.Core.Models;

/// <summary>
/// A compile contribution refused a node because the workflow definition it targets has no live Published artifact
/// the compile can pin, such as a Dispatch Workflow whose target is not published (yet). The compile wraps it in
/// <see cref="WorkflowExecutableCompilationException"/>; a caller that publishes several workflows can read it to
/// publish the target first or to report the dependency.
/// </summary>
public sealed class WorkflowExecutableTargetNotPublishedException(
    string executableNodeId,
    string targetDefinitionId,
    string message)
    : ArgumentException(message)
{
    /// <summary>The node that targets the workflow definition.</summary>
    public string ExecutableNodeId { get; } = executableNodeId;

    /// <summary>The targeted workflow definition id.</summary>
    public string TargetDefinitionId { get; } = targetDefinitionId;

    /// <summary>
    /// The first <see cref="WorkflowExecutableTargetNotPublishedException"/> in <paramref name="exception"/>'s chain of
    /// inner exceptions (an aggregate's included), or <c>null</c>.
    /// </summary>
    public static WorkflowExecutableTargetNotPublishedException? Find(Exception? exception)
    {
        var pending = new Stack<Exception>();
        if (exception is not null)
            pending.Push(exception);
        var visited = new HashSet<Exception>(ReferenceEqualityComparer.Instance);
        while (pending.TryPop(out var current))
        {
            if (!visited.Add(current))
                continue;
            if (current is WorkflowExecutableTargetNotPublishedException found)
                return found;
            if (current is AggregateException aggregate)
                foreach (var inner in aggregate.InnerExceptions.Reverse())
                    pending.Push(inner);
            else if (current.InnerException is { } inner)
                pending.Push(inner);
        }

        return null;
    }
}
