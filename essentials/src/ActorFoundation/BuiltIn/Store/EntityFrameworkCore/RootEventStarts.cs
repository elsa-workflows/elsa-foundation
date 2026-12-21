using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.StartTargetStatements;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

/// <summary>The host's exact immutable publication and material selection for one authored entry node.</summary>
public sealed record EventStartRegistration(string Node, string Key, string ActivationId, string SourceReferenceId, string ArtifactId,
    string ExecutableSelection, Contract.StartSpec Template)
{
    /// <summary>The authored durable mode. An absent value uses Balanced.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Mode { get; init; }

    /// <summary>Checks the registration's storage bounds before its upstream publication becomes authoritative.</summary>
    public static void ValidatePublication(string slot, IReadOnlyList<EventStartRegistration> registrations) =>
        RootEventStarts.ValidatePublication(slot, registrations);
}

public enum EventRegistrationResult { Applied, Duplicate, Stale, Conflict }

public sealed record EventStartTarget(string Tenant, string Id, string Slot, long Revision, string EventId, string Key,
    string? Payload, EventStartRegistration Registration);

/// <summary>A pending target and its position in the physical insertion order.</summary>
public sealed record EventStartScanItem(long Ordinal, EventStartTarget Target);

/// <summary>Trusted Event registration and selected-target relay bound to one physical store and tenant.</summary>
public interface IEventStartAdmissions
{
    Task<EventRegistrationResult> ApplyAsync(string slot, long revision, IReadOnlyList<EventStartRegistration> registrations, CancellationToken cancellationToken);
    Task<IReadOnlyList<EventStartTarget>> ListAsync(string? after, CancellationToken cancellationToken);
    Task<Contract.Admission> AdmitAsync(string target, Func<EventStartTarget, Contract.StartSpec> start, ProtectRootStartAsync protect,
        CancellationToken cancellationToken);
    Task<bool> ConfirmDrainedAsync(string slot, long revision, CancellationToken cancellationToken);

    /// <summary>Prunes one bounded page of settled receipts past the supported replay window.</summary>
    Task<int> PruneSettledAsync(CancellationToken cancellationToken) => Task.FromResult(0);
}

/// <summary>Bounded sweeps of accepted targets under a fixed provider insertion ceiling.</summary>
public interface IOrderedEventStartAdmissions : IEventStartAdmissions
{
    Task<long> ReadPendingTailAsync(CancellationToken cancellationToken);
    Task<IReadOnlyList<EventStartScanItem>> ReadPendingPageAsync(long after, long through, int limit, CancellationToken cancellationToken);
}

/// <summary>Provider-owned registrations and accepted event starts. Removing a registration leaves its selected targets intact.</summary>
internal static partial class RootEventStarts
{
    internal const string Slots = "FoundationEventStartSlots";
    internal const string Registrations = "FoundationEventStartRegistrations";
    internal const string Targets = "FoundationEventStartTargets";
    private const string OutsideEventIdPrefix = "~protected-public/1:";
    internal const string MatchIndex = "IX_FoundationEventStartRegistrations_Match";
    internal const string PendingIndex = "IX_FoundationEventStartTargets_Pending";
    internal const string SlotPendingIndex = "IX_FoundationEventStartTargets_SlotPending";
    internal const string MatchColumns = """("Tenant", "Key", "Slot", "Node")""";
    internal const string PendingColumns = """("Tenant", "Id") WHERE "Reference" IS NULL""";
    internal const string SlotPendingColumns = """("Tenant", "Slot", "Revision") WHERE "Reference" IS NULL""";
    internal const string ReceiptIndex = "IX_FoundationEventStartTargets_Receipt";
    internal const string ReceiptColumns = """("Tenant", "ReceiptUntil", "Id") WHERE "Reference" IS NOT NULL""";
    internal const string ScanIndex = "IX_FoundationEventStartTargets_Scan";
    internal const string ScanColumns = """("Tenant", "Ordinal") WHERE "Reference" IS NULL""";
    internal const string Source = "/*event-start-source*/";
    internal const long ReplayWindowMilliseconds = 60 * 60 * 1000;
    internal const int PageSize = 64;

    internal static string SlotColumns(bool sqlite)
    {
        var (text, number) = Types(sqlite);
        return $"""
            "Tenant" {text} NOT NULL, "Slot" {text} NOT NULL,
            "Revision" {number} NOT NULL CHECK ("Revision" > 0),
            "Fingerprint" {text} NOT NULL, PRIMARY KEY ("Tenant", "Slot")
            """;
    }

    internal static string RegistrationColumns(bool sqlite)
    {
        var (text, _) = Types(sqlite);
        return $"""
            "Tenant" {text} NOT NULL, "Slot" {text} NOT NULL, "Node" {text} NOT NULL,
            "Key" {text} NOT NULL, "Authority" {text} NOT NULL,
            PRIMARY KEY ("Tenant", "Slot", "Node"),
            FOREIGN KEY ("Tenant", "Slot") REFERENCES "{Slots}" ("Tenant", "Slot")
            """;
    }

    internal static string TargetColumns(bool sqlite, bool retainsReceipts, bool orderedScan)
    {
        var (text, number) = Types(sqlite);
        var receiptColumn = retainsReceipts ? $""" "ReceiptUntil" {number} NOT NULL CHECK ("ReceiptUntil" >= 0), """ : "";
        var ordinalColumn = !orderedScan ? "" : sqlite
            ? """ "Ordinal" INTEGER PRIMARY KEY AUTOINCREMENT, """
            : """ "Ordinal" bigint GENERATED ALWAYS AS IDENTITY UNIQUE CHECK ("Ordinal" > 0), """;
        var targetKey = sqlite && orderedScan ? """UNIQUE ("Tenant", "Id")""" : """PRIMARY KEY ("Tenant", "Id")""";
        return $"""
            "Tenant" {text} NOT NULL, "Id" {text} NOT NULL, "Slot" {text} NOT NULL, "Node" {text} NOT NULL,
            "Revision" {number} NOT NULL CHECK ("Revision" > 0),
            "Key" {text} NOT NULL, "EventId" {text} NOT NULL, "Authority" {text}, "Payload" {text},
            "Reference" {text} UNIQUE REFERENCES "FoundationRootBirths" ("Reference"),
            "Intent" {text}, "BirthFingerprint" {text}, {receiptColumn}{ordinalColumn}{targetKey},
            CHECK (("Reference" IS NULL AND "Authority" IS NOT NULL AND "Intent" IS NULL AND "BirthFingerprint" IS NULL)
                OR ("Reference" IS NOT NULL AND "Authority" IS NULL AND "Payload" IS NULL AND "Intent" IS NOT NULL AND "BirthFingerprint" IS NOT NULL))
            """;
    }

    private static (string Text, string Number) Types(bool sqlite) => sqlite
        ? ("TEXT COLLATE BINARY", "INTEGER") : ("""text COLLATE "C" """, "bigint");

    private sealed record RegistrationRow(string Node, string Key, string Authority);

    // A slot update and authored publisher take the same event-key locks. The slot is guarded first so
    // a concurrent higher revision cannot replace the old key set before it has been locked.
    internal static async Task<EventRegistrationResult> ApplyAsync(KernelDb db, string tenant, string slot, long revision,
        IReadOnlyList<EventStartRegistration> registrations, Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        RequireTransaction(db, bind);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(revision);
        var rows = EncodePublication(slot, registrations, tenant);
        if (!db.UsesRootEventStartReceipts && registrations.Any(registration => registration.Mode is not null))
            throw new ArgumentException("The selected Event profile does not store authored persistence modes.");
        var envelope = JsonSerializer.Serialize(rows);
        var fingerprint = FoundationRootCreator.OperationDigest(envelope);

        var statements = StartTargetStatements.For(db);
        await statements.LockSlotAsync(db, tenant, slot, token);
        var prior = await statements.ReadSlotAsync(db, tenant, slot, bind, token);
        if (!prior.SourceReady) throw SourceChanged();
        if (revision < prior.Revision) return EventRegistrationResult.Stale;
        if (revision == prior.Revision)
            return prior.Fingerprint == fingerprint ? EventRegistrationResult.Duplicate : EventRegistrationResult.Conflict;

        await statements.LockKeysAsync(db, tenant, slot, rows.Select(row => row.Key), bind, token);
        if (await statements.UpsertSlotAsync(db, tenant, slot, revision, fingerprint, bind, token) != 1) throw SourceChanged();
        await statements.DeleteRegistrationsAsync(db, tenant, slot, bind, token);
        if (rows.Count == 0)
        {
            if (!await statements.IsSourceReadyAsync(db, bind, token)) throw SourceChanged();
            return EventRegistrationResult.Applied;
        }

        if (await statements.InsertRegistrationsAsync(db, tenant, slot, envelope, bind, token) != rows.Count) throw SourceChanged();
        return EventRegistrationResult.Applied;
    }

    internal static void ValidatePublication(string slot, IReadOnlyList<EventStartRegistration> registrations) =>
        EncodePublication(slot, registrations, null);

    private static List<RegistrationRow> EncodePublication(string slot, IReadOnlyList<EventStartRegistration> registrations, string? tenant)
    {
        RequireName(slot);
        if (registrations.Count > FoundationMetadataLimits.MaxTurnSends) throw new ArgumentException("Too many event starts for one publication.");
        var rows = new List<RegistrationRow>(registrations.Count);
        var names = new HashSet<string>(StringComparer.Ordinal);
        long bytes = 0;
        foreach (var registration in registrations.OrderBy(item => item.Node, StringComparer.Ordinal))
        {
            Validate(registration);
            if (!names.Add(registration.Node)) throw new ArgumentException("A publication has more than one event start on the same node.");
            var authority = DurableKeyJson.Write(registration);
            bytes += Encoding.UTF8.GetByteCount(authority);
            if (bytes > FoundationMetadataLimits.MessageContentBytes)
                throw new ArgumentException("The publication event registrations exceed their storage budget.");
            rows.Add(new(registration.Node, tenant is null ? registration.Key : Qualify(tenant, registration.Key), authority));
        }
        return rows;
    }

    internal static async Task<(int Count, long Bytes)> CaptureAsync(KernelDb db, EventRow publication, long publicationUntil, int available, long availableBytes,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var matches = await FindMatchesAsync(db, publication.FoundationTenant!, publication.Key, available + 1, bind, token);
        if (matches.Count == 0) return default;
        var packedPayload = PackPayload(publication.Payload);
        var payloadBytes = packedPayload is null ? 0 : Encoding.UTF8.GetByteCount(packedPayload);
        var bytes = matches.Sum(match => match.Bytes!.Value + payloadBytes);
        if (matches.Count > available || bytes > availableBytes)
            throw new StoreException(Failure.Definite, "The authored event's start targets exceed the atomic delivery limit.");
        await InsertMatchesAsync(db, publication, publicationUntil, matches, packedPayload, bind, token);
        return (matches.Count, bytes);
    }

    private static string? PackPayload(string? payload) => payload is null ? null : DurableKeyJson.Write(payload);

    private static async Task<List<MatchRow>> FindMatchesAsync(KernelDb db, string tenant, string key, int limit,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        RequireTransaction(db, bind);
        var matches = await StartTargetStatements.For(db).FindMatchesAsync(db, tenant, key, limit, bind, token);
        if (!matches[0].SourceReady) throw SourceChanged();
        return matches is [{ Slot: null }] ? [] : matches;
    }

    private static async Task InsertMatchesAsync(KernelDb db, EventRow publication, long publicationUntil,
        List<MatchRow> matches, string? packedPayload, Func<FormattableString, FormattableString>? bind, CancellationToken token,
        string? stagedOccurrence = null)
    {
        var tenant = publication.FoundationTenant!;
        // The key lock (or SQLite writer) keeps the bounded quote current. Only matched rows load the registered authority.
        var identities = JsonSerializer.Serialize(matches.Select(match => new
        {
            match.Slot, match.Node, match.Revision,
            Id = TargetId(tenant, publication.Id, match.Slot!, match.Node!)
        }));
        var written = await StartTargetStatements.For(db).InsertMatchesAsync(db, identities, tenant, publication.Key, publication.Id,
            packedPayload, publicationUntil, stagedOccurrence, bind, token);
        if (written != matches.Count) throw SourceChanged();
    }

    // The cursor belongs to one scan. A new sweep must restart from null so a later publication behind it is found.
    internal static async Task<IReadOnlyList<EventStartTarget>> ListAsync(KernelDb db, string tenant, string? after,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        RequireTransaction(db, bind);
        var rows = await StartTargetStatements.For(db).ListTargetsAsync(db, tenant, after, bind, token);
        if (!rows[0].SourceReady) throw SourceChanged();
        return rows[0].Id is null ? [] : rows.Select(row => Project(db, tenant, row)).ToArray();
    }

    internal static async Task<(EventStartTarget? Pending, string? Settled)> ReadWorkAsync(KernelDb db, string tenant, string target,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        RequireTransaction(db, bind);
        var row = await StartTargetStatements.For(db).ReadTargetAsync(db, tenant, target, bind, token);
        if (!row.SourceReady || row.Reference is not null && !row.Birth) throw SourceChanged();
        if (row.Id is null) throw Refused();
        return row.Reference is { } reference ? (null, reference) : (Project(db, tenant, row), null);
    }

    private static EventStartTarget Project(KernelDb db, string tenant, TargetRow row)
    {
        var authority = ReadRegistration(row.Authority!);
        var storedEventId = row.EventId!;
        if (Qualify(tenant, authority.Key) != row.Key || row.Id != TargetId(tenant, storedEventId, row.Slot!, authority.Node))
            throw SourceChanged();
        var eventId = storedEventId;
        if (storedEventId.StartsWith(OutsideEventIdPrefix, StringComparison.Ordinal))
        {
            if (!db.UsesProtectedPublicEventStarts) throw SourceChanged();
            string[] identity;
            try { identity = DurableKeyJson.Read<string[]>(storedEventId[OutsideEventIdPrefix.Length..]); }
            catch (JsonException) { throw SourceChanged(); }
            if (identity is not [{ } occurrence, { Length: > 0 } publicId] ||
                !FoundationRootCreator.IsGeneratedReference(occurrence) ||
                publicId.StartsWith('~') || !FoundationMetadataLimits.FitsName(publicId))
                throw SourceChanged();
            eventId = publicId;
        }
        return new(tenant, row.Id!, row.Slot!, row.Revision!.Value, eventId, authority.Key,
            row.Payload is { } body ? DurableKeyJson.Read<string>(body) : null, authority);
    }

    // Under the target lock, the prepared start may only use the admission metadata frozen with this exact target.
    // A fulfilled target proves exact birth independently of the ordinary (expiring) start receipt.
    internal static async Task<string?> CheckTargetAsync(KernelDb db, string tenant, string id, StartSpec spec,
        Func<FormattableString, FormattableString>? bind, bool lockRow, CancellationToken token)
    {
        RequireTransaction(db, bind);
        var statements = StartTargetStatements.For(db);
        var row = await statements.CheckTargetAsync(db, tenant, id, lockRow, bind, token);
        if (!row.SourceReady) throw SourceChanged();
        if (row.Id is null) throw Refused();
        if (row.Reference is { } reference)
        {
            // A locked target can be refreshed after the winner commits while its birth is still
            // outside this statement's earlier snapshot. Read the proof again while holding the target.
            if (!row.Birth && (!statements.LocksTarget(lockRow) ||
                (await ReadWorkAsync(db, tenant, id, bind, token)).Settled != reference)) throw SourceChanged();
            return row.Intent == Intent(spec) ? reference : throw Refused();
        }
        var registration = ReadRegistration(row.Authority!);
        if (registration.Template.Type != spec.Model || registration.Template.TypeData != spec.Definition ||
            (History)registration.Template.History != spec.History || spec.Ephemeral) throw Refused();
        return null;
    }

    internal static async Task SettleAsync(KernelDb db, string tenant, string id, StartSpec spec, PreparedRootStart stage,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        if (await StartTargetStatements.For(db).SettleAsync(db, tenant, id, stage, Intent(spec), bind, token) != 1)
            throw SourceChanged();
    }

    internal static Task<int> PruneSettledAsync(KernelDb db, string tenant,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        RequireTransaction(db, bind);
        return db.UsesRootEventStartReceipts ? StartTargetStatements.For(db).PruneSettledAsync(db, tenant, bind, token) : Task.FromResult(0);
    }

    internal static async Task<Contract.Admission> RelayAsync(string target, Func<EventStartTarget, Contract.StartSpec> start,
        Func<CancellationToken, Task<(EventStartTarget? Pending, string? Settled)>> read,
        Func<StartSpec, CancellationToken, Task<Contract.Admission?>> admit, CancellationToken caller)
    {
        if (!FoundationRootCreator.IsGeneratedReference(target)) return new(Contract.AdmissionOutcome.Refused);
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(caller);
        budget.CancelAfter(RootPreparedStarts.OneWayBudget);
        try
        {
            var (pending, settled) = await read(budget.Token);
            if (settled is not null) return new(Contract.AdmissionOutcome.Duplicate, new Contract.ActorRef(settled));
            var selected = start(pending ?? throw SourceChanged());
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

    internal static async Task<bool> ConfirmDrainedAsync(KernelDb db, string tenant, string slot, long revision,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        RequireTransaction(db, bind);
        return await StartTargetStatements.For(db).ConfirmDrainedAsync(db, tenant, slot, revision, bind, token);
    }

    internal static string Operation(string target) => "~prepared-event-start/1:" + target;

    private static string TargetId(string tenant, string publication, string slot, string node) =>
        FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new { tenant, publication, slot, node }));
    private static string Intent(StartSpec spec) => FoundationRootCreator.OperationDigest(DurableKeyJson.Write(spec));
    private static string Qualify(string tenant, string key) => tenant + "_" + key;
    private static RootAdmissionRefused Refused() => new(Contract.RefusalReason.TargetMismatch, TimeSpan.Zero);
    private static StoreFormatException SourceChanged() => new("The selected event-start source changed or is incomplete.");

    private static EventStartRegistration ReadRegistration(string authority)
    {
        var registration = DurableKeyJson.Read<EventStartRegistration>(authority);
        Validate(registration);
        return registration;
    }

    private static void Validate(EventStartRegistration registration)
    {
        RequireName(registration.Node);
        RequireName(registration.ActivationId);
        RequireName(registration.SourceReferenceId);
        RequireName(registration.ArtifactId);
        var separator = registration.Key.IndexOf(':');
        if (separator <= 0 || separator == registration.Key.Length - 1 ||
            !FoundationMetadataLimits.FitsLiveWaitName(registration.Key) ||
            registration.Key[..separator].Any(char.IsWhiteSpace) ||
            !FoundationMetadataLimits.FitsContent(registration.ExecutableSelection, FoundationMetadataLimits.TypeDataBytes) ||
            string.IsNullOrEmpty(registration.ExecutableSelection) || registration.Mode is not (null or "Durable") ||
            registration.Template is not { Input: null, Ephemeral: false } template || !Enum.IsDefined(template.History) ||
            !FoundationMetadataLimits.FitsName(template.Type) ||
            !FoundationMetadataLimits.FitsContent(template.TypeData, FoundationMetadataLimits.TypeDataBytes))
            throw new ArgumentException("The event start registration does not carry a bounded authored authority.");
    }

    private static void RequireName(string value)
    {
        if (!FoundationMetadataLimits.FitsLiveWaitName(value)) throw new ArgumentException("The event start identity is invalid.");
    }

    private static void RequireTransaction(KernelDb db, Func<FormattableString, FormattableString>? bind)
    {
        if (!db.UsesRootEventStarts || db.Database.CurrentTransaction is null || db.Database.IsNpgsql() != (bind is not null))
            throw new StoreFormatException("Event starts require the selected provider transaction and profile.");
    }

    internal static FormattableString Bind(FormattableString query, Func<FormattableString, FormattableString>? bind) =>
        bind?.Invoke(query) ?? EfStore.UseSqliteRootClock(FormattableStringFactory.Create(
            query.Format.Replace(Source, """SELECT true AS "SourceReady" """, StringComparison.Ordinal), query.GetArguments()));
}
