namespace Elsa.Attention.Core;

public sealed record AttentionContributorContext(
    AttentionQueryContext Query,
    AttentionExecutionBudget Budget,
    IReadOnlyDictionary<string, string> Thresholds);

public sealed class AttentionExecutionBudget(int maxDownstreamCalls)
{
    private int _remaining = maxDownstreamCalls;

    public int RemainingDownstreamCalls => Math.Max(Volatile.Read(ref _remaining), 0);

    public void ConsumeDownstreamCall()
    {
        if (Interlocked.Decrement(ref _remaining) < 0)
            throw new AttentionBudgetExceededException();
    }
}

public sealed class AttentionBudgetExceededException()
    : Exception("The attention contributor exceeded its downstream call budget.");
