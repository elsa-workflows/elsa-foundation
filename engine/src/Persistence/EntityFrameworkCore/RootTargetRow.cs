using Elsa.Workflows.Engine.Actors;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>The checkpoint columns that decide whether a message or an operator command fits.</summary>
internal sealed record RootTargetRow(InstanceStatus Status, bool Suspended, long? TerminalRevision, long? TerminalAt, long? ParkRevision,
    long? ParkAt, bool Clearing)
{
    // A mark that is only half there still counts. No selection can match it, because a selection has both parts.
    internal RootTarget Read() => new(Status, Suspended,
        TerminalRevision is null && TerminalAt is null ? null : new(TerminalRevision ?? 0, TerminalAt ?? 0),
        ParkRevision is null && ParkAt is null ? null : new(ParkRevision ?? 0, ParkAt ?? 0), Clearing);
}
