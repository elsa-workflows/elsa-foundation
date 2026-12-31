using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Serving;

internal sealed record EngineOperatorIngress(
    Func<Func<BoundScope, ActorRef, string, bool>, CancellationToken, Task<IIngress>> Open,
    Func<CancellationToken, ValueTask<long>> ReadClock,
    Func<BoundScope, ActorRef, string, RecoverMode, CancellationToken, ValueTask<bool>>? CanRecover = null);
