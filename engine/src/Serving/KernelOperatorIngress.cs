using Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Serving;

internal sealed record KernelOperatorIngress(
    Func<Func<BoundScope, ActorRef, string, bool>, CancellationToken, Task<IIngress>> Open,
    Func<CancellationToken, ValueTask<long>> ReadClock,
    Func<BoundScope, ActorRef, string, CancellationToken, ValueTask<bool>>? CanRetryDelivery = null);
