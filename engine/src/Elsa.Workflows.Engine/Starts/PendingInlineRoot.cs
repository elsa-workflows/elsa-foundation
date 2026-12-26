using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Starts;

/// <summary>
/// The caller's side of a start handed over in memory, from the hand-over until the caller has its answer: the
/// receipt it awaits, and the bytes that count against the worker's limit for such starts.
/// </summary>
internal sealed record PendingInlineRoot(int Partition, TaskCompletionSource<InlineRootResult> Receipt,
    InlineRootCreatorWitness? Witness, long Bytes)
{
    /// <summary>The start ended Faulted, and only the save of that fault is still under way (<see cref="TurnOutcome.SavesOnlyFault"/>).</summary>
    public bool SavingFault { get; set; }

    public void Complete(InlineRootResult result)
    {
        if (SavingFault && result.Disposition != InlineRootDisposition.Committed) AnswerUnsavedFault();
        else Receipt.TrySetResult(result);
    }

    public void AnswerUnsavedFault() => Receipt.TrySetResult(new(InlineRootDisposition.WriteFree, InstanceStatus.Faulted));
}
