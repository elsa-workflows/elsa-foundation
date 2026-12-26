using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Starts;

/// <summary>A start handed over in memory that waits for the worker's pass, with the receipt its caller awaits.</summary>
internal sealed record QueuedInlineRoot(long Generation, Message Creator, int Partition, long Epoch, object Material,
    TaskCompletionSource<InlineRootResult> Receipt);
