using Kernel.Durable;
using Kernel.Runtime;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Foundation.Hosting;

/// <summary>What <see cref="InlineRootRequests"/> asks of the store behind a local owner.</summary>
internal interface IInlineRootStore
{
    /// <summary>The admission pressure of the owner's node.</summary>
    RootAdmissionPressure? AdmissionPressure { get; }

    /// <summary>Lets the owner's first turns run before they are stored. Call it once, before the worker is bound.</summary>
    /// <param name="atomicPrimary">When set, the first turns of <paramref name="scope"/> commit together with their executable protection.</param>
    Task EnableInlineRootsAsync(Contract.BoundScope scope, Func<StartSpec, object, bool> validate, ProtectRootStartAsync protect,
        TimeSpan receiptWindow, CancellationToken token, Contract.BoundScope? additionalScope,
        Func<Contract.ActorStatus, bool>? allowsAdditionalWriteFreeCompletion, ProtectInlineCommitAsync? atomicPrimary, CommitGroup? commitGroup);

    /// <summary>Gives an exact start to the owner's worker. Null when the worker cannot take it now.</summary>
    (Contract.ActorRef Reference, Task<InlineRootResult> Outcome)? QueueInlineRoot(Worker worker, string operationId, StartSpec start,
        object material, Action<InstanceRef>? wake, Contract.BoundScope? selectedScope, HeldRootRequest? held);
}
