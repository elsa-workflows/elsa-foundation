using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Serving;

internal sealed record EngineOperatorIngress(
    Func<Func<BoundScope, ActorRef, string, bool>, CancellationToken, Task<IIngress>> Open,
    Func<CancellationToken, ValueTask<long>> ReadClock,
    Func<BoundScope, ActorRef, string, CancellationToken, ValueTask<bool>>? CanRetryDelivery = null);
