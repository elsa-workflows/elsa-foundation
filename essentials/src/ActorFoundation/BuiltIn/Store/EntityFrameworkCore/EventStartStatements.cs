using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The database operations of public Event starts for one engine (#6350 step 3): start registrations, the creator intents a
/// publication captures from them, and their dispatch. A member owns one operation's statements, parameters and result reading.
/// <c>bind</c> is the caller's source check, which <see cref="RootPublicEventStarts.Bind"/> applies to the member's statement
/// text; SQLite passes none.
/// </summary>
internal abstract class EventStartStatements
{
    internal sealed record CaptureQuote(bool SourceReady, long Count, long Bytes);
    internal sealed record CapturedStart(bool SourceReady, string? Registration, string? Key, string? Wait, string? EventId,
        string? Start, string? Payload, bool? PayloadEscaped);
    internal sealed record Issuer(byte[] Key, int Partitions);
    internal sealed record StoredInput(string Id, long Scope, string Kind, string Header, string? Payload, long? KeepUntil, string? ReplyTo);
    internal sealed record PreparedStart(string Registration, InstanceRef Actor, string Reference, string Fingerprint, StoredInput Creator,
        StoredInput Event);
    internal sealed record MatchCandidate(bool SourceReady, string? Wait, string? Registration, long? TemplateBytes);
    internal sealed record CatchUpStep(bool SourceReady, string? Registration, long? After, long? Through,
        long? Ordinal, long? KeepUntil, string? Occurrence, long? PageEnd);

    internal static EventStartStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresEventStartStatements.Instance
        : db.Database.IsSqlite() ? SqliteEventStartStatements.Instance
        : throw new NotSupportedException("Public Event starts have no statements for this database engine.");

    /// <summary>Deletes the start registration of the key's wait. Returns 0 when it has none or the source is not ready.</summary>
    internal abstract Task<int> DeleteStartAsync(KernelDb db, string tenant, string key, string wait,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>
    /// Registers the wait's start, catching up through the key's latest publication. A registration with the same start keeps
    /// its row. Returns 0 when it is unchanged or the source is not ready.
    /// </summary>
    internal abstract Task<int> UpsertStartAsync(KernelDb db, string tenant, string key, string wait, string start, long retainedFrom,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>
    /// Whether the source is ready, after a registration wrote no row. SQLite's source is always ready, so it reads nothing.
    /// </summary>
    internal abstract Task<bool> IsSourceReadyAsync(KernelDb db, Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>How many start registrations the key has, up to one past <paramref name="available"/>, and their template bytes.</summary>
    internal abstract Task<CaptureQuote> QuoteCaptureAsync(KernelDb db, string tenant, string key, int available,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>Captures one creator intent per start registration of the key for the publication. Returns how many it captured.</summary>
    internal abstract Task<int> CaptureTargetsAsync(KernelDb db, string tenant, string key, string eventId, string publication,
        string? payload, bool escaped, Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>
    /// The publication's captured intents that have no root yet, in wait order, only those of
    /// <paramref name="selectedRegistrations"/> when given. The first row always carries whether the source is ready; with no
    /// intent it is the only row and names no registration.
    /// </summary>
    internal abstract Task<List<CapturedStart>> ReadTargetsAsync(KernelDb db, string tenant, string publication,
        IReadOnlyList<string>? selectedRegistrations, Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>The root issuer, or null when it is missing or the source is not ready.</summary>
    internal abstract Task<Issuer?> ReadIssuerAsync(KernelDb db, Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>
    /// Writes each prepared start's root birth, its creator and Event inputs, the creator first, and binds the captured intent to
    /// the root.
    /// </summary>
    internal abstract Task DispatchAsync(KernelDb db, string tenant, string publication, List<PreparedStart> starts,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>One row with whether the source is ready and, when the key has a start registration, one of its waits.</summary>
    internal abstract Task<MatchCandidate> FindMatchAsync(KernelDb db, string tenant, string key,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>
    /// One page of the key's start registrations after <paramref name="after"/> in wait order, with their template bytes. The
    /// first row always carries whether the source is ready; with no registration it is the only row and names no wait.
    /// </summary>
    internal abstract Task<List<MatchCandidate>> ReadMatchPageAsync(KernelDb db, string tenant, string key, string? after,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>Captures the creator intents of the selected waits for the publication. A captured registration keeps its intent.</summary>
    internal abstract Task<int> CaptureSelectedAsync(KernelDb db, RootPublicEventDispatch.Publication publication, List<string> waits,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>One start registration that has publications to catch up, with whether the source is ready.</summary>
    internal abstract Task<RootPublicEventStarts.CatchUpKey> FindCatchUpAsync(KernelDb db,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>The registration's catch-up cursor and the first retained publication in its next ordinal page.</summary>
    internal abstract Task<CatchUpStep> ReadCatchUpStepAsync(KernelDb db, RootPublicEventStarts.CatchUpKey target,
        Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>Captures the registration's creator intent for the publication at <paramref name="ordinal"/>. Returns how many it captured.</summary>
    internal abstract Task<int> CaptureCatchUpAsync(KernelDb db, RootPublicEventStarts.CatchUpKey target, long? ordinal,
        string registration, Func<FormattableString, FormattableString>? bind, CancellationToken token);

    /// <summary>Moves the registration's catch-up cursor from <paramref name="after"/> to <paramref name="through"/>. Returns how many it moved.</summary>
    internal abstract Task<int> AdvanceCatchUpAsync(KernelDb db, RootPublicEventStarts.CatchUpKey target, string registration,
        long? after, long? through, Func<FormattableString, FormattableString>? bind, CancellationToken token);
}
