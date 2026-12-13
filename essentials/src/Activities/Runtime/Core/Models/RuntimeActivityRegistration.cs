using Elsa.Activities.Runtime.Core.Contracts;

namespace Elsa.Activities.Runtime.Core.Models;

/// <summary>Contributes a module-owned declaration while the activity still uses the legacy runtime contract.</summary>
public sealed record RuntimeActivityRegistration(Type ActivityType, Func<IServiceProvider, string?>? Unavailable = null,
    Func<IRuntimeActivityCapabilities, string?>? Availability = null, bool UseNativeTwin = false)
{
    /// <summary>Creates the module's runtime activity from the invocation scope when it uses a legacy input adapter.</summary>
    public Func<IServiceProvider, IActivity>? Create { get; init; }
}

/// <summary>Capabilities that determine which legacy activities a composed runtime can run.</summary>
public interface IRuntimeActivityCapabilities
{
    bool Schedules { get; }
    bool Timers { get; }
    bool Children { get; }
    bool HttpEndpoints { get; }
    bool Decisions { get; }
    bool UserTaskWaits { get; }
}
