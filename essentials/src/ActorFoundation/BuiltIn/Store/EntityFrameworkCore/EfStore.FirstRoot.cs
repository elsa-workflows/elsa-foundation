using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    // The generic load treats every root state family as unknown and leaves its bytes intact.
    private const string StableBodyMarker = "wire";
    private bool? _rootStableBody;
    private bool RootStableBody => _rootStableBody ??= ReadRootStableBody();

    private bool ReadRootStableBody()
    {
        using var db = create();
        return db.UsesRootStableBody;
    }

    internal const int RootContentBytes = 16 * 1024 * 1024 - 24 * 1024;

    // The capability set chooses the one prefix (RootStateFamily.Of).
    private static string RootStatePrefix(KernelDb db) => db.RootStateFamily.Prefix;

    internal sealed record RootImage(CreationAddress Actor, string Model, string Definition, string TypeData,
        IReadOnlyDictionary<string, string> Labels, string? State, int StateVersion, long Revision)
    {
        internal string? Parent { get; init; }
        internal string? Children { get; init; }
        internal string? Fault { get; init; }
        internal long? ParkAt { get; init; }
        internal string? Jobs { get; init; }
        internal long? NextJobGeneration { get; init; }
        internal History History { get; init; }
        internal InstanceStatus Status { get; init; }
        internal bool Suspended { get; init; }
        internal long? TerminalRevision { get; init; }
        internal long? TerminalAt { get; init; }
        internal long AsOf { get; init; }
    }

    internal sealed record RootHeader(string Model, string Definition, string TypeData, KeyValuePair<string, string>[] Labels, bool EscapedState);

    // DurableKeyJson writes JSON escapes of up to six bytes per admitted UTF-8 byte.
    // A tagged UTF-16 wire is smaller than that bound. Charge all five label wrappers
    // as well as the two bounded label strings in each wrapper.
    private static readonly int RootVariableHeaderBytes = 6 * HeaderLimits.VariableHeaderReserve +
        DurableKeyJson.Write(Enumerable.Repeat(new KeyValuePair<string, string>("", ""), HeaderLimits.MaxLabels).ToArray()).Length - 2;

    private static int RootTerminalHeaderBytes(string model, string definition) =>
        Encoding.UTF8.GetByteCount(DurableKeyJson.Write(new RootHeader(model, definition, "", [], false))) + RootVariableHeaderBytes;


    private abstract record QualifiedRootCheckpoint(long JournalRevision)
    {
        internal virtual long RevisionFor(string actor) => JournalRevision;
        internal virtual bool WritesJournal(string actor) => false;
        internal virtual ValueTask CheckBeforeWriteAsync(KernelDb db, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        internal abstract Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken cancellationToken);
    }

    private sealed record FirstRootCheckpoint(string Tenant, string Reference, Message Creator, InstanceRow Row, string Header,
        byte[]? Wire, long Growth) : QualifiedRootCheckpoint(Row.Revision)
    {
        internal RootChildEffects? ChildEffects { get; init; }
        internal (long BirthTableOid, long Sequence)? CreatorSource { get; init; }

        internal override async ValueTask CheckBeforeWriteAsync(KernelDb db, CancellationToken cancellationToken)
        {
            var (escape, state) = StoredState.EncodingParts(Row);
            var terminalHeader = db.UsesRootTermination && Row.Status == InstanceStatus.Running
                ? RootTerminalHeaderBytes(Creator.Start!.Model, Creator.Start.Definition) : 0;
            var reserve = Math.Max(0, terminalHeader - Encoding.UTF8.GetByteCount(Header));
            var bytes = db.UsesRootStableBody
                ? StableContentBytes(RootStatePrefix(db), state, Header, Wire, Row.Jobs, reserve, Row.Status == InstanceStatus.Running ? Growth : 0)
                : await MeasureRootContentAsync(db, RootStatePrefix(db).Length + escape.Length + reserve, state, Header,
                    Row.Jobs, cancellationToken);
            if (bytes > RootContentBytes) throw new StoreException(Failure.Definite, RootContentFailure);
        }

        internal override async Task<bool> BindCheckpointAsync(KernelDb db, CancellationToken cancellationToken)
        {
            if (db.UsesSqliteRootRuntime) return await BindSqliteFirstRootAsync(db, this, cancellationToken);
            if (db.UsesRootChildren && Row is { Status: InstanceStatus.Faulted, Fault: not null })
                return await BindPostgresCreatorParkAsync(db, this, cancellationToken);
            // The existing transaction owns the fence. Return the exact deleted envelope for application-side
            // comparison. A missing bind or changed envelope returns false and rolls back all effects.
            var family = RootStatePrefix(db);
            var fingerprint = CreationProtocol.Fingerprint(Creator.Start, Creator.Kind, Creator.Payload);
            // A first turn that ends the root marks it terminal: Finished, or a Faulted or Cancelled end of a family that ends it.
            var finished = Row.Status == InstanceStatus.Finished ||
                Row.Status is InstanceStatus.Faulted or InstanceStatus.Cancelled && db.RootStateFamily.Ends(Row.Status);
            // Seek the candidate through the Instances primary key's collation, then verify the exact birth join.
            var candidates = await db.Messages.FromSqlInterpolated(AddRootWire(db, $"""
                WITH consumed AS (
                    DELETE FROM "Messages" m USING "FoundationRootBirths" b
                    WHERE b."Creator" = m."Id" AND b."Actor" = m."Target" AND b."Partition" = m."Partition"
                        AND b."Reference" = {Reference} AND b."Tenant" = {Tenant} AND b."Creation" = 1
                        AND ({CreatorSource?.BirthTableOid}::bigint IS NULL OR b.tableoid::bigint = {CreatorSource?.BirthTableOid}
                            AND m."Seq" = {CreatorSource?.Sequence}::bigint)
                        AND m."Id" = {Creator.InboxKey.Id} AND m."InboxScope" = 0 AND NOT m."Done"
                        AND m."KeepUntil" IS NULL AND m."EventMatch" IS NULL
                        AND m."Due" <= floor(extract(epoch from clock_timestamp()) * 1000)::bigint
                    RETURNING m.*
                ), bound AS (
                    UPDATE "Instances" i SET "FoundationReference" = b."Reference", "FoundationTenant" = b."Tenant",
                        "FoundationHeader" = {Header}, "State" = {family} || i."State", /*root-wire*/
                        "FoundationTerminalRevision" = CASE WHEN {finished} THEN {JournalRevision} ELSE NULL END,
                        "FoundationTerminalAt" = CASE WHEN {finished} THEN floor(extract(epoch from clock_timestamp()) * 1000)::bigint ELSE NULL END
                    FROM "FoundationRootBirths" b JOIN consumed m ON b."Creator" = m."Id" AND b."Actor" = m."Target"
                    WHERE b."Reference" = {Reference} AND b."Tenant" = {Tenant}
                        AND b."Actor" = {Creator.Target.Id} AND b."Creation" = 1 AND b."Creator" = {Creator.InboxKey.Id}
                        AND b."Fingerprint" = {fingerprint} AND i."Id" = {Creator.Target.Id}
                        AND i."Id" = b."Actor" AND i."Partition" = b."Partition"
                        AND i."Revision" = {JournalRevision} AND i."Status" = {(int)Row.Status} AND i."FoundationReference" IS NULL
                        AND (NOT {finished} OR NOT EXISTS (SELECT 1 FROM "Subscriptions" WHERE "Instance" = i."Id"))
                    RETURNING i."Id"
                )
                SELECT consumed.* FROM consumed JOIN bound ON bound."Id" = consumed."Target"
                """, Wire)).AsNoTracking().ToListAsync(cancellationToken);
            if (candidates.Count != 1) return false;
            await WriteRootListAsync(db, Creator.Target.Id, Header, cancellationToken);
            return MatchesCreator(PostgresRootAdmission.DecodeCreator(candidates[0], db.UsesRootChildren)) &&
                (ChildEffects is null || await ChildEffects.BindAsync(db, Tenant, cancellationToken));
        }

        internal bool MatchesCreator(Message admitted) =>
            admitted.Id == Creator.Id && admitted.Target == Creator.Target && admitted.InboxKey == Creator.InboxKey &&
            admitted.Start == Creator.Start && admitted.Payload == Creator.Payload && admitted.Due == Creator.Due &&
            admitted.KeepUntil == Creator.KeepUntil && admitted.ReplyTo == Creator.ReplyTo &&
            admitted.Sender == Creator.Sender && admitted.SenderCreation == Creator.SenderCreation;
    }

    /// <summary>The manual first Running checkpoint of a generated root, with its creator as the sole input.
    /// The Worker qualifies immediate completion through its regular turn path.</summary>
    internal ValueTask<Committed> CommitFirstRootAsync(string tenant, string reference, Message creator,
        PartitionFence fence, TimeSpan lease, string? state, int stateVersion, string typeData,
        IReadOnlyDictionary<string, string> labels, string journal, CancellationToken cancellationToken = default) =>
        CommitPreparedRootAsync(fence, lease, PrepareFirstRoot(tenant, reference, creator, fence, state, stateVersion, typeData, labels, journal), cancellationToken);

    private PreparedRoot PrepareFirstRoot(string tenant, string reference, Message creator,
        PartitionFence fence, string? state, int stateVersion, string typeData,
        IReadOnlyDictionary<string, string> labels, string journal, RootJobState? jobState = null, InstanceStatus status = InstanceStatus.Running, long terminalGrowth = 0,
        string? creatorFault = null, (long BirthTableOid, long Sequence)? creatorSource = null, long revision = 1)
    {
        RequireQualifiedRootWriter();
        if (revision < 1 || creator.Start is not { Creation: { Generation: 1, Previous: 0 } } start ||
            creator.TargetCreation != 1 || creator.Kind != Kinds.Start || creator.Target.Partition != fence.Partition ||
            creator.InboxKey != new InboxKey("root:" + creator.Target.Id) || creator.Payload != start.Input ||
            (creator.BindFoundationChild ? _rootChildReference is null || creator.Sender is null || creator.SenderCreation != 1
                : start.Parent is not null || creator.Sender is not null || start.Creation.Intent != FoundationRootCreator.OperationDigest(creator.Id)))
            throw new ArgumentException("First root checkpoint requires the admitted exact creator.", nameof(creator));
        var stable = RootStableBody;
        var (storedState, header) = EncodeRootContent(start.Model, start.Definition, stable && state is not null ? StableBodyMarker : state, stateVersion, typeData, labels, journal);
        var wire = stable && state is not null ? RootSelfContent.Encode(state) : null;
        // Model and definition are in the qualified header, including values that PostgreSQL text cannot carry.
        var row = new InstanceRow(creator.Target.Id, "", "", status, "null", revision, null,
            Fault: creatorFault is null ? null : DurableKeyJson.Write(creatorFault), History: start.History, StateVersion: stateVersion, Jobs: jobState?.Jobs).WithFoundationState(storedState)
            with { NextJobGeneration = jobState?.NextGeneration };
        // BindCheckpointAsync settles the exact, due creator before this same transaction lands.
        var turn = new TurnCommit(row.Id, row, null, [], [], [], [], [], journal);
        return new(turn, new FirstRootCheckpoint(tenant, reference, creator, row, header, wire, terminalGrowth)
            { CreatorSource = creatorSource });
    }

    private static (string? State, string Header) EncodeRootContent(string model, string definition, string? state,
        int stateVersion, string typeData, IReadOnlyDictionary<string, string> labels, string? journal)
    {
        if (stateVersion < 1 || !FoundationMetadataLimits.FitsContent(typeData, FoundationMetadataLimits.TypeDataBytes))
            throw new ArgumentException("Invalid qualified root checkpoint header.");

        var captured = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, value) in labels)
        {
            if (captured.Count == HeaderLimits.MaxLabels || key is null || value is null || Encoding.UTF8.GetByteCount(key) > 1024 ||
                Encoding.UTF8.GetByteCount(value) > 1024 || !captured.TryAdd(key, value))
                throw new ArgumentException("A root checkpoint accepts five ordinally distinct labels of at most 1,024 UTF-8 bytes per key and value.", nameof(labels));
        }

        if (journal is not null)
        {
            using var entries = JsonDocument.Parse(journal);
            if (entries.RootElement.ValueKind != JsonValueKind.Array)
                throw new ArgumentException("Qualified root checkpoint journal entries must form an array.", nameof(journal));
        }

        var escaped = state is not null && (state.Contains('\0') || DurableKeyJson.HasUnpairedSurrogate(state));
        var storedState = escaped ? DurableKeyJson.Write(state) : state;
        var header = DurableKeyJson.Write(new RootHeader(model, definition, typeData, captured.ToArray(), escaped));
        return (storedState, header);
    }

    private const string RootContentFailure = "The encoded PostgreSQL checkpoint exceeds its storage budget.";

    internal static ValueTask<long> MeasureRootContentAsync(KernelDb db, int framing, string state, string header,
        string? jobs, CancellationToken cancellationToken, bool comparePriorSize = false)
    {
        // The known framing is ASCII. The remaining 24 KiB covers bounded identifiers and scalars.
        // ASCII stores the same way in all PostgreSQL encodings. For small non-ASCII values,
        // four bytes per code unit are enough to prove the row fits without querying the server.
        var units = (long)state.Length + header.Length + (jobs?.Length ?? 0);
        if (framing + 4 * units <= RootContentBytes)
            return new(framing + 4 * units);
        var utf8 = (long)Encoding.UTF8.GetByteCount(state) + Encoding.UTF8.GetByteCount(header)
            + (jobs is null ? 0 : Encoding.UTF8.GetByteCount(jobs));
        // Every non-ASCII UTF-16 code unit adds at least one byte to the UTF-8 count.
        // Each such unit can add up to three bytes in the database encoding.
        var bound = framing + units + 3 * (utf8 - units);
        if (utf8 == units || bound <= RootContentBytes)
            return new(bound);
        var asciiBytes = framing + Math.Max(0, 2 * units - utf8);
        if (!comparePriorSize && asciiBytes > RootContentBytes)
            return new(asciiBytes);
        return new(db.Database.SqlQuery<long>($"""
            SELECT {framing}::bigint + octet_length({state}) + octet_length({header}) + coalesce(octet_length({jobs}::text), 0) AS "Value"
            """).SingleAsync(cancellationToken));
    }

    private static FormattableString AddRootWire(KernelDb db, FormattableString sql, byte[]? wire) =>
        db.UsesRootStableBody ? FormattableStringFactory.Create(
            sql.Format.Replace("/*root-wire*/", $$""" "FoundationStateWire" = {{{sql.ArgumentCount}}}, """, StringComparison.Ordinal),
            [.. sql.GetArguments(), wire]) : sql;

    // The exact stable-body row content. Jobs count as in MeasureRootContentAsync; only a job-protocol set writes them.
    internal static long StableContentBytes(string family, string stored, string header, byte[]? wire, string? jobs, int reserve, long growth)
    {
        if (growth < 0 || growth > RootContentBytes) return (long)RootContentBytes + 1;
        return (long)family.Length + stored.Length + Encoding.UTF8.GetByteCount(header) +
            (wire?.Length ?? 0) + (jobs is null ? 0 : Encoding.UTF8.GetByteCount(jobs)) + reserve + growth;
    }

    private sealed record PhysicalRoot(string Id, long Creation, string State, byte[]? Wire, int StateVersion, long Revision, string Header,
        History History, InstanceStatus Status, bool Suspended, long? TerminalRevision, long? TerminalAt, long AsOf,
        string? Jobs, long? NextJobGeneration, string? Fault, long? ParkAt, string? Parent, string? Children);

    internal async Task<RootImage?> ReadFirstRootAsync(string tenant, string reference,
        CancellationToken cancellationToken = default, bool requireIsolatedTestRunProfile = false)
    {
        await using var db = create();
        if (requireIsolatedTestRunProfile && !db.UsesRootDirectTestRuns) return null;
        // The model's protection decision must see the same physical checkpoint as retirement.
        await using var transaction = await BeginPinnedRootOperationAsync(db, cancellationToken);
        // The SQLite runtime verified the marker and catalog in BeginPinnedRootOperationAsync.
        if (transaction is null && !db.UsesSqliteRootRuntime &&
            (db.UsesRootValueProtocol || db.UsesRootTimedJobIssuance || db.UsesRootTimedJobSettlement || db.UsesRootReplyProtocol || db.UsesRootStableBody))
            await RequireStoreVersionsAsync(db, cancellationToken);
        return await ReadFirstRootImageAsync(db, tenant, reference, cancellationToken);
    }

    private static async Task<RootImage?> ReadFirstRootImageAsync(KernelDb db, string tenant, string reference,
        CancellationToken cancellationToken)
    {
        FormattableString query = $"""
            SELECT i."Id", b."Creation", i."State", /*root-wire*/ AS "Wire", i."StateVersion", i."Revision", i."FoundationHeader" AS "Header",
                i."History", i."Status", i."Suspended", i."FoundationTerminalRevision" AS "TerminalRevision", i."FoundationTerminalAt" AS "TerminalAt",
                /*root-read-clock*/ AS "AsOf",
                i."Jobs", i."NextJobGeneration", i."Fault", /*root-park-at*/ AS "ParkAt", i."Parent", i."Children"
            FROM "Instances" i JOIN "FoundationRootBirths" b ON b."Reference" = i."FoundationReference"
                AND /*root-actor-address*/ AND b."Tenant" = i."FoundationTenant"
            WHERE /*root-tenant*/ = {tenant} AND /*root-reference*/ = {reference}
                AND i."Partition" = b."Partition" AND NOT i."Retired"
            """;
        // PostgreSQL can seek the birth by its logical key and the checkpoint by its primary key.
        // Keep the ordinal comparison as well, since the primary-key collation need not be ordinal.
        var postgres = db.Database.IsNpgsql();
        query = FormattableStringFactory.Create(query.Format
            .Replace("/*root-actor-address*/", postgres
                ? """i."Id" = b."Actor" COLLATE pg_catalog."default" AND i."Id" COLLATE pg_catalog."C" = b."Actor" """
                : """b."Actor" = i."Id" """, StringComparison.Ordinal)
            .Replace("/*root-tenant*/", postgres ? """b."Tenant" """ : """i."FoundationTenant" """, StringComparison.Ordinal)
            .Replace("/*root-reference*/", postgres ? """b."Reference" """ : """i."FoundationReference" """, StringComparison.Ordinal),
            query.GetArguments());
        var physical = await db.Database.SqlQuery<PhysicalRoot>(WithPhysicalRootColumns(db, query)).SingleOrDefaultAsync(cancellationToken);
        return physical is null ? null : DecodePhysicalRoot(db, physical);
    }

    private static FormattableString WithPhysicalRootColumns(KernelDb db, FormattableString query) =>
        FormattableStringFactory.Create(
            query.Format.Replace("/*root-wire*/", db.UsesRootStableBody ? """i."FoundationStateWire" """ : "NULL::bytea", StringComparison.Ordinal)
                .Replace("/*root-park-at*/", db.UsesSqliteRootRuntime || db.UsesRootParkOpening && db.UsesRootTimedJobSettlement
                    ? """i."FoundationParkAt" """ : "NULL::bigint", StringComparison.Ordinal)
                .Replace("/*root-read-clock*/", db.UsesSqliteRootRuntime ? SqliteCommitDialect.MillisecondClock : "floor(extract(epoch from statement_timestamp()) * 1000)::bigint",
                    StringComparison.Ordinal),
            query.GetArguments());

    private static RootImage DecodePhysicalRoot(KernelDb db, PhysicalRoot physical)
    {
        var family = RootStatePrefix(db);
        if (!physical.State.StartsWith(family, StringComparison.Ordinal))
            throw new StoreException(Failure.Definite, "Unsupported qualified actor checkpoint.");
        var header = DurableKeyJson.Read<RootHeader>(physical.Header);
        var logical = StoredState.Restore(new(physical.Id, header.Model, header.Definition, InstanceStatus.Running,
            physical.State[family.Length..], physical.Revision, null, Creation: physical.Creation));
        string? state;
        if (db.UsesRootStableBody)
        {
            if (header.EscapedState || logical.FoundationNullState != (physical.Wire is null) ||
                !logical.FoundationNullState && logical.State != StableBodyMarker)
                throw new StoreException(Failure.Definite, "Invalid PostgreSQL stable-body checkpoint.");
            try { state = physical.Wire is null ? null : RootSelfContent.Decode(physical.Wire); }
            catch (Exception error) when (error is FormatException or DecoderFallbackException)
            {
                throw new StoreException(Failure.Definite, "Invalid PostgreSQL stable-body encoding.", error);
            }
        }
        else state = logical.FoundationNullState ? null : header.EscapedState ? DurableKeyJson.Read<string>(logical.State) : logical.State;
        return new(new(physical.Id, physical.Creation), header.Model, header.Definition, header.TypeData,
            header.Labels.ToDictionary(StringComparer.Ordinal), state, physical.StateVersion, physical.Revision)
            {
                History = physical.History, Status = physical.Status, Suspended = physical.Suspended, TerminalRevision = physical.TerminalRevision,
                Fault = (db.UsesRootParkArrivals || physical.ParkAt is not null) && physical.Fault is not null
                    ? DurableKeyJson.Read<string>(physical.Fault) : null,
                Parent = physical.Parent, Children = physical.Children, ParkAt = physical.ParkAt,
                TerminalAt = physical.TerminalAt, AsOf = physical.AsOf, Jobs = physical.Jobs, NextJobGeneration = physical.NextJobGeneration
            };
    }
}
