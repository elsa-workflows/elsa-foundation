using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Persistence.Server;

public static partial class ServerHosting
{
    /// <summary>Binds trusted Event registration and relay to the selected database and tenant.</summary>
    public static IEventStartAdmissions BindEventStarts(Func<EngineDb> create, ActorCore.BoundScope scope, ServerDirectRequests? requests = null)
    {
        ArgumentNullException.ThrowIfNull(create);
        ArgumentNullException.ThrowIfNull(scope);
        requests?.RequireSharedStore(create);
        return new RootAdmission(create, TimeSpan.Zero, requests?.Pressure, requests?.Wake).BindEventStarts(scope);
    }
}
