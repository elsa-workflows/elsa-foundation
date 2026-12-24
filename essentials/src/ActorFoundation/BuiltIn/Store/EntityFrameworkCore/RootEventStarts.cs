using System.Text;
using System.Text.Json;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.StartTargetStatements;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

/// <summary>Provider-owned registrations and accepted event starts. Removing a registration leaves its selected targets intact.</summary>
internal static partial class RootEventStarts
{
    private const string OutsideEventIdPrefix = "~protected-public/1:";
    internal const long ReplayWindowMilliseconds = 60 * 60 * 1000;
    internal const int PageSize = 64;

    private sealed record RegistrationRow(string Node, string Key, string Authority);

    // A slot update and authored publisher take the same event-key locks. The slot is guarded first so
    // a concurrent higher revision cannot replace the old key set before it has been locked.
    internal static async Task<EventRegistrationResult> ApplyAsync(KernelDb db, string tenant, string slot, long revision,
        IReadOnlyList<EventStartRegistration> registrations, CancellationToken token)
    {
        RequireTransaction(db);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(revision);
        var rows = EncodePublication(slot, registrations, tenant);
        var envelope = JsonSerializer.Serialize(rows);
        var fingerprint = FoundationRootCreator.OperationDigest(envelope);

        var statements = StartTargetStatements.For(db);
        await statements.LockSlotAsync(db, tenant, slot, token);
        var prior = await statements.ReadSlotAsync(db, tenant, slot, token);
        if (revision < prior?.Revision) return EventRegistrationResult.Stale;
        if (revision == prior?.Revision)
            return prior.Fingerprint == fingerprint ? EventRegistrationResult.Duplicate : EventRegistrationResult.Conflict;

        await statements.LockKeysAsync(db, tenant, slot, rows.Select(row => row.Key), token);
        if (await statements.UpsertSlotAsync(db, tenant, slot, revision, fingerprint, token) != 1) throw RowsChanged();
        await statements.DeleteRegistrationsAsync(db, tenant, slot, token);
        if (rows.Count != 0 && await statements.InsertRegistrationsAsync(db, tenant, slot, envelope, token) != rows.Count) throw RowsChanged();
        return EventRegistrationResult.Applied;
    }

    private static List<RegistrationRow> EncodePublication(string slot, IReadOnlyList<EventStartRegistration> registrations, string tenant) =>
        [.. EventStartRegistration.Encode(slot, registrations)
            .Select(item => new RegistrationRow(item.Registration.Node, Qualify(tenant, item.Registration.Key), item.Authority))];

    private static string? PackPayload(string? payload) => payload is null ? null : DurableKeyJson.Write(payload);

    private static Task<List<MatchRow>> FindMatchesAsync(KernelDb db, string tenant, string key, int limit, CancellationToken token)
    {
        RequireTransaction(db);
        return StartTargetStatements.For(db).FindMatchesAsync(db, tenant, key, limit, token);
    }

    private static async Task InsertMatchesAsync(KernelDb db, EventRow publication, long publicationUntil,
        List<MatchRow> matches, string? packedPayload, string stagedOccurrence, CancellationToken token)
    {
        var tenant = publication.FoundationTenant!;
        // The key lock (or SQLite writer) keeps the bounded quote current. Only matched rows load the registered authority.
        var identities = JsonSerializer.Serialize(matches.Select(match => new
        {
            match.Slot, match.Node, match.Revision,
            Id = TargetId(tenant, publication.Id, match.Slot, match.Node)
        }));
        var written = await StartTargetStatements.For(db).InsertMatchesAsync(db, identities, tenant, publication.Key, publication.Id,
            packedPayload, publicationUntil, stagedOccurrence, token);
        if (written != matches.Count) throw RowsChanged();
    }

    // The cursor belongs to one scan. A new sweep must restart from null so a later publication behind it is found.
    internal static async Task<IReadOnlyList<EventStartTarget>> ListAsync(KernelDb db, string tenant, string? after, CancellationToken token)
    {
        RequireTransaction(db);
        var rows = await StartTargetStatements.For(db).ListTargetsAsync(db, tenant, after, token);
        return rows.Select(row => Project(tenant, row)).ToArray();
    }

    internal static async Task<(EventStartTarget? Pending, string? Settled)> ReadWorkAsync(KernelDb db, string tenant, string target, CancellationToken token)
    {
        RequireTransaction(db);
        var row = await StartTargetStatements.For(db).ReadTargetAsync(db, tenant, target, token);
        if (row is null) throw Refused();
        if (row.Reference is not null && !row.Birth) throw RowsChanged();
        return row.Reference is { } reference ? (null, reference) : (Project(tenant, row), null);
    }

    private static EventStartTarget Project(string tenant, TargetRow row)
    {
        var authority = ReadRegistration(row.Authority!);
        var storedEventId = row.EventId;
        if (Qualify(tenant, authority.Key) != row.Key || row.Id != TargetId(tenant, storedEventId, row.Slot, authority.Node))
            throw RowsChanged();
        var eventId = storedEventId;
        if (storedEventId.StartsWith(OutsideEventIdPrefix, StringComparison.Ordinal))
        {
            string[] identity;
            try { identity = DurableKeyJson.Read<string[]>(storedEventId[OutsideEventIdPrefix.Length..]); }
            catch (JsonException) { throw RowsChanged(); }
            if (identity is not [{ } occurrence, { Length: > 0 } publicId] ||
                !FoundationRootCreator.IsGeneratedReference(occurrence) ||
                publicId.StartsWith('~') || !FoundationMetadataLimits.FitsName(publicId))
                throw RowsChanged();
            eventId = publicId;
        }
        return new(tenant, row.Id, row.Slot, row.Revision, eventId, authority.Key,
            row.Payload is { } body ? DurableKeyJson.Read<string>(body) : null, authority);
    }

    // Under the target lock, the prepared start may only use the admission metadata frozen with this exact target.
    // A fulfilled target proves exact birth independently of the ordinary (expiring) start receipt.
    internal static async Task<string?> CheckTargetAsync(KernelDb db, string tenant, string id, StartSpec spec, bool lockRow, CancellationToken token)
    {
        RequireTransaction(db);
        var statements = StartTargetStatements.For(db);
        var row = await statements.CheckTargetAsync(db, tenant, id, lockRow, token);
        if (row is null) throw Refused();
        if (row.Reference is { } reference)
        {
            // A locked target can be refreshed after the winner commits while its birth is still
            // outside this statement's earlier snapshot. Read the proof again while holding the target.
            if (!row.Birth && (!statements.LocksTarget(lockRow) ||
                (await ReadWorkAsync(db, tenant, id, token)).Settled != reference)) throw RowsChanged();
            return row.Intent == Intent(spec) ? reference : throw Refused();
        }
        var registration = ReadRegistration(row.Authority!);
        if (registration.Template.Type != spec.Model || registration.Template.TypeData != spec.Definition ||
            (History)registration.Template.History != spec.History || spec.Ephemeral) throw Refused();
        return null;
    }

    internal static async Task SettleAsync(KernelDb db, string tenant, string id, StartSpec spec, PreparedRootStart stage, CancellationToken token)
    {
        if (await StartTargetStatements.For(db).SettleAsync(db, tenant, id, stage, Intent(spec), token) != 1)
            throw RowsChanged();
    }

    internal static Task<int> PruneSettledAsync(KernelDb db, string tenant, CancellationToken token)
    {
        RequireTransaction(db);
        return StartTargetStatements.For(db).PruneSettledAsync(db, tenant, token);
    }

    internal static async Task<Contract.Admission> RelayAsync(string target, Func<EventStartTarget, Contract.StartSpec> start,
        Func<CancellationToken, Task<(EventStartTarget? Pending, string? Settled)>> read,
        Func<StartSpec, CancellationToken, Task<Contract.Admission?>> admit, CancellationToken caller)
    {
        if (!FoundationRootCreator.IsGeneratedReference(target)) return new(Contract.AdmissionOutcome.Refused);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(caller);
        budget.CancelAfter(ProtectedStartRules.OneWayBudget);
        try
        {
            var (pending, settled) = await read(budget.Token);
            if (settled is not null) return new(Contract.AdmissionOutcome.Duplicate, new Contract.ActorRef(settled));
            var selected = start(pending ?? throw RowsChanged());
            var spec = new StartSpec(selected.Type, selected.TypeData, selected.Input, Ephemeral: selected.Ephemeral,
                History: (History)selected.History);
            return await admit(spec, budget.Token) ?? Unavailable();
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested && !caller.IsCancellationRequested) { return Unavailable(); }
        catch (RootAdmissionRefused refusal) { return refusal.Admission; }
        catch (MetadataLimitExceeded) { return new(Contract.AdmissionOutcome.Refused); }

        static Contract.Admission Unavailable() => new(Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.NodeBusy,
            RetryAfter: TimeSpan.FromSeconds(1));
    }

    internal static async Task<bool> ConfirmDrainedAsync(KernelDb db, string tenant, string slot, long revision, CancellationToken token)
    {
        RequireTransaction(db);
        return await StartTargetStatements.For(db).ConfirmDrainedAsync(db, tenant, slot, revision, token);
    }

    internal static string Operation(string target) => "~prepared-event-start/1:" + target;

    private static string TargetId(string tenant, string publication, string slot, string node) =>
        FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new { tenant, publication, slot, node }));
    private static string Intent(StartSpec spec) => FoundationRootCreator.OperationDigest(DurableKeyJson.Write(spec));
    private static string Qualify(string tenant, string key) => tenant + "_" + key;
    private static RootAdmissionRefused Refused() => new(Contract.RefusalReason.TargetMismatch, TimeSpan.Zero);
    private static StoreFormatException RowsChanged() => new("The selected event start rows changed or are incomplete.");

    private static EventStartRegistration ReadRegistration(string authority)
    {
        var registration = DurableKeyJson.Read<EventStartRegistration>(authority);
        registration.Validate();
        return registration;
    }

    private static void RequireTransaction(KernelDb db)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Event starts require a transaction.");
    }
}
