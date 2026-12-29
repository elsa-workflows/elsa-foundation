namespace Elsa.Workflows.Engine.Durable;

/// <summary>Read the current partition before taking the in-memory admission lock. Queue without taking the turn lock.</summary>
internal sealed class InMemoryStartOwner(string node, Func<int?> partition, Func<Message, bool> queue)
{
    internal string Node => node;
    internal int? InlinePartition => partition();
    internal bool TryQueueInlineStart(Message creator) => queue(creator);
}
