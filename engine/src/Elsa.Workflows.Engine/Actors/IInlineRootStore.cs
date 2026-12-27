using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Partitions;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>What <see cref="InlineRootRequests"/> asks of the store behind a local owner.</summary>
internal interface IInlineRootStore
{
    /// <summary>The limits of the owner's host, which its other owners share.</summary>
    RootAdmissionPressure? AdmissionPressure { get; }

    /// <summary>Lets the owner's first turns run before they are stored. Call it once, before the worker is bound.</summary>
    /// <param name="atomicPrimary">When set, the first turns of <paramref name="scope"/> commit together with their executable protection.</param>
    Task EnableInlineRootsAsync(Contract.BoundScope scope, Func<StartSpec, object, bool> validate, ProtectRootStartAsync protect,
        TimeSpan receiptWindow, CancellationToken token, Contract.BoundScope? additionalScope,
        ProtectInlineCommitAsync? atomicPrimary, CommitGroup? commitGroup);

    /// <summary>Gives an exact start to the owner's worker. Null when the worker cannot take it now.</summary>
    (ActorCore.ActorRef Reference, Task<InlineRootResult> Outcome)? QueueInlineRoot(Worker worker, string operationId, StartSpec start,
        object material, Action<InstanceRef>? wake, Contract.BoundScope? selectedScope, HeldRootRequest? held);
}
