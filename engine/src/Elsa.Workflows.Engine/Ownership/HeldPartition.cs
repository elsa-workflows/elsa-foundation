namespace Elsa.Workflows.Engine.Ownership;

/// <summary>One virtual partition while a worker holds its fence: the epoch it holds it in, and its position.</summary>
internal sealed class HeldPartition(long epoch, long position)
{
    public readonly long Epoch = epoch;
    public long Position = position;
}
