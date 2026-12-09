namespace Elsa.Activities.Runtime.Core.Models;

/// <summary>Contributes a module-owned declaration while the activity still uses the legacy runtime contract.</summary>
public sealed record RuntimeActivityRegistration(Type ActivityType, Func<IServiceProvider, string?>? Unavailable = null,
    Func<IRuntimeActivityCapabilities, string?>? Availability = null, bool UseNativeTwin = false);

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
