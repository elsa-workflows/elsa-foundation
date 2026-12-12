using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of public Event dispatch for one engine (#6350 step 3): the publish ticket in the publisher's
/// inbox, the publication's dispatch cursor, and the installed Event host authority. A member owns one operation's
/// statements, parameters and result reading. <c>bind</c> is the caller's source check, which
/// <see cref="RootPublicEventStarts.Bind"/> applies to the member's statement text; SQLite passes none.
/// </summary>
internal abstract class EventDispatchStatements
{
    internal sealed record WorkRow(bool SourceReady, string? Tenant, string? Key, string? EventId, string? Payload, bool? PayloadEscaped,
        long? KeepUntil, string? LiveThroughInstance, string? LiveThroughWait, bool? LiveComplete, string? StartThrough,
        bool? StartsComplete);
    internal sealed record BoundHost(bool SourceReady, string? ActorType, bool? ProtectsStarts);

    internal static EventDispatchStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresEventDispatchStatements.Instance
        : db.Database.IsSqlite() ? SqliteEventDispatchStatements.Instance
        : throw new NotSupportedException("Public Event dispatch has no statements for this database engine.");

    /// <summary>The database clock in Unix milliseconds.</summary>
    internal abstract Task<long> ReadClockAsync(KernelDb db, CancellationToken token);

    /// <summary>
    /// Enqueues the publish ticket on its target with <paramref name="header"/>, kept until its receipt lapses. Returns how many
    /// it wrote: 0 when the source is not ready.
    /// </summary>
    internal abstract Task<int> EnqueueTicketAsync(KernelDb db, RootPublicEventTicket ticket, string header,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>Marks the ticket's pending dispatch dead-lettered. Returns how many it changed.</summary>
    internal abstract Task<int> DeadLetterDispatchAsync(KernelDb db, RootPublicEventTicket ticket,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>
    /// Moves the dead-lettered ticket at <paramref name="sequence"/> off its target to the publisher with
    /// <paramref name="header"/>, done and kept until <paramref name="until"/>. Returns how many it moved.
    /// </summary>
    internal abstract Task<int> DeadLetterTicketAsync(KernelDb db, RootPublicEventTicket ticket, InstanceRef publisher, string header,
        long until, long sequence, int attempts, bool fromPark, Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>
    /// Applies <paramref name="mutation"/> to the ticket at <paramref name="sequence"/> while it is not done, guarded by its
    /// trial epoch. <paramref name="header"/> is the materialized header, and <paramref name="keepUntil"/> the authored
    /// receipt's deadline. Returns how many it changed.
    /// </summary>
    internal abstract Task<int> ChangeTicketAsync(KernelDb db, RootPublicEventTicket ticket, long sequence, int attempts, long? epoch,
        RootPublicEventTicket.Change mutation, string? header, long keepUntil, Func<FormattableString, FormattableString>? bind,
        CancellationToken token);

    /// <summary>Records the publication's pending dispatch by its ticket. Returns 0 when the source is not ready.</summary>
    internal abstract Task<int> InsertDispatchAsync(KernelDb db, string occurrence, string ticket, string target, int partition,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>
    /// The ticket's pending dispatch with its publication. One row carries whether the source is ready; with no pending
    /// dispatch it names no tenant.
    /// </summary>
    internal abstract Task<WorkRow> ReadDispatchAsync(KernelDb db, string occurrence, string ticket, string target, int partition,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>
    /// Moves the pending dispatch from <paramref name="before"/> to <paramref name="next"/> with <paramref name="status"/>.
    /// Returns how many it changed.
    /// </summary>
    internal abstract Task<int> AdvanceDispatchAsync(KernelDb db, string occurrence, RootPublicEventDispatch.Cursor before,
        RootPublicEventDispatch.Cursor next, int status, Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>Installs the Event host authority of a new store.</summary>
    internal abstract Task<int> InsertHostAsync(KernelDb db, RootPublicEventHost host, CancellationToken token);

    /// <summary>The installed Event host authority, with whether the source is ready.</summary>
    internal abstract Task<BoundHost> ReadHostAsync(KernelDb db, Func<FormattableString, FormattableString>? bind, CancellationToken token);
}
