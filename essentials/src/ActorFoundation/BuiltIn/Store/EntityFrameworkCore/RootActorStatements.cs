using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Kernel.EntityFramework.EfStore;

namespace Kernel.EntityFramework;

/// <summary>
/// The root actor reads for one engine (#6350 step 3): the actor point read, the actor list page, the inbox page, and the
/// generated-root value read and write. A member owns one operation's statements, parameters, format checks and result reading.
/// </summary>
internal abstract class RootActorStatements
{
    internal static RootActorStatements For(KernelDb db) =>
        db.Database.IsNpgsql() ? PostgresRootActorStatements.Instance
        : db.Database.IsSqlite() ? SqliteRootActorStatements.Instance
        : throw new NotSupportedException("Root actor reads have no statements for this database engine.");

    /// <summary>The tenant's root <paramref name="reference"/> in the actor list with the read time, or null when it is not listed.</summary>
    internal abstract Task<(RootListItem Item, long AsOf)?> ReadActorAsync(KernelDb db, string tenant, string reference,
        CancellationToken cancellationToken);

    /// <summary>
    /// Up to <paramref name="limit"/> of the tenant's listed roots after <paramref name="after"/> that match the filters, with
    /// the read time.
    /// </summary>
    internal abstract Task<RootListPage> ReadListAsync(KernelDb db, string tenant, string after, string? type, int? status,
        KeyValuePair<string, string>[] labels, long? endedBefore, bool? parked, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// Up to <paramref name="limit"/> inbox entries of the tenant's root <paramref name="reference"/> after
    /// <paramref name="afterSeq"/> and <paramref name="afterOccurrence"/>, with the read time.
    /// </summary>
    internal abstract Task<RootInboxPage> ReadInboxAsync(KernelDb db, string tenant, string reference, long afterSeq,
        string afterOccurrence, int limit, CancellationToken cancellationToken);

    /// <summary>
    /// The payload of the value <paramref name="reference"/> with <paramref name="digest"/> that the root <paramref name="actor"/>
    /// of <paramref name="header"/> stored, or null when it has none.
    /// </summary>
    internal abstract Task<byte[]?> ReadValueAsync(KernelDb db, FoundationDispatchHeader header, CreationAddress actor,
        FoundationValueReference reference, string digest, CancellationToken token);

    /// <summary>
    /// Stores <paramref name="payload"/> under <paramref name="digest"/> for <paramref name="actor"/> unless it is stored
    /// already, returning one row: whether the stored value is this payload.
    /// </summary>
    internal abstract Task<List<bool>> WriteValueAsync(KernelDb db, CreationAddress actor, string digest, byte[] payload,
        CancellationToken token);

    /// <summary>Whether <paramref name="error"/> says a relation or column an actor read names does not exist.</summary>
    internal abstract bool IsUnreadableSchema(Exception error);

    /// <summary>
    /// Whether <paramref name="error"/> says the engine rejected an actor point or list read while analysing it, as it may when
    /// the store's schema changed, so the store's version marker should be checked before the error is passed on.
    /// </summary>
    internal abstract bool IsRejectedSchema(Exception error);

    /// <summary>
    /// Whether <paramref name="error"/> says the engine rejected an inbox read while analysing it, or a feature it uses, so the
    /// store's version marker should be checked before the error is passed on.
    /// </summary>
    internal abstract bool IsRejectedInboxSchema(Exception error);
}

/// <summary>
/// The PostgreSQL root actor reads: one statement each, with the store marker, definitions stamp and source readiness; and the
/// generated-root value statements.
/// </summary>
internal sealed partial class PostgresRootActorStatements : RootActorStatements
{
    internal static readonly PostgresRootActorStatements Instance = new();

    private PostgresRootActorStatements() { }

    internal override bool IsUnreadableSchema(Exception error) =>
        error is PostgresException { SqlState: PostgresErrorCodes.UndefinedTable or PostgresErrorCodes.UndefinedColumn };

    internal override bool IsRejectedSchema(Exception error) =>
        error is PostgresException postgres && postgres.SqlState.StartsWith("42", StringComparison.Ordinal) &&
        postgres.SqlState != PostgresErrorCodes.InsufficientPrivilege;

    internal override bool IsRejectedInboxSchema(Exception error) =>
        error is PostgresException postgres && (postgres.SqlState == PostgresErrorCodes.FeatureNotSupported ||
            postgres.SqlState.StartsWith("42", StringComparison.Ordinal) && postgres.SqlState != PostgresErrorCodes.InsufficientPrivilege);

    /// <summary>
    /// Completes an actor list <paramref name="query"/>: the projector readiness check, the projected columns, the parent, the
    /// filter encoding and the definitions stamp. The retention quote uses it too.
    /// </summary>
    internal static FormattableString ActorListQuery(KernelDb db, ActorListProjection projection, FormattableString query)
    {
        var args = query.GetArguments();
        var triggers = projection.ListTriggers;
        string Parameter(int offset) => FormattableString.Invariant($"{{{args.Length + offset}}}");
        var readiness = $$"""
            EXISTS (
                SELECT 1 FROM pg_catalog.pg_class relation
                WHERE relation.oid = to_regclass('"Instances"')
                    AND {{Parameter(2)}} = (
                        SELECT count(*) FROM pg_catalog.pg_trigger source
                        JOIN pg_catalog.pg_proc installed ON installed.oid = source.tgfoid
                            AND installed.pronamespace = relation.relnamespace AND installed.proname = source.tgname
                        WHERE source.tgrelid = relation.oid
                            AND source.tgname::text = ANY({{Parameter(0)}}) AND source.tgenabled IN ('O', 'A'))
                    AND (NOT {{Parameter(1)}} OR 2 = (
                        SELECT count(*) FROM pg_catalog.pg_class dependency
                        WHERE dependency.relnamespace = relation.relnamespace AND dependency.oid IN (
                            to_regclass('"FoundationActorList"'), to_regclass('"KernelStoreVersions"'))))
            )
            """;
        var sql = query.Format
            .Replace("/*actor-list-ready*/", readiness, StringComparison.Ordinal)
            .Replace("/*terminal-mark*/", projection.TerminalMarkColumn, StringComparison.Ordinal)
            .Replace("/*park-at*/", projection.ParkAtColumn, StringComparison.Ordinal)
            .Replace("/*park-fault*/", projection.ParkFaultColumn, StringComparison.Ordinal)
            .Replace("/*park-revision*/", projection.ParkRevisionColumn, StringComparison.Ordinal)
            .Replace("/*park-resolution*/", projection.ParkResolutionColumn, StringComparison.Ordinal)
            .Replace("/*parent*/", db.UsesRootChildren ? RootChildParentProjection(postgres: true) : "NULL::text", StringComparison.Ordinal)
            .Replace("/*filter*/", projection.SchemaBound ? "" : "kernel_actor_list_filter", StringComparison.Ordinal)
            .Replace("/*filter-cast*/", projection.SchemaBound ? "::jsonb" : "", StringComparison.Ordinal);
        return FormattableStringFactory.Create(StoreDefinitionsRevision.AddPostgresStampSql(sql), [.. args, triggers, projection.SchemaBound, triggers.Length]);
    }

    internal override async Task<(RootListItem Item, long AsOf)?> ReadActorAsync(KernelDb db, string tenant, string reference,
        CancellationToken cancellationToken)
    {
        var expected = db.RequiredFormat;
        var projection = ActorListProjection.Of(db);
        var row = await db.Database.SqlQuery<RootPointRow>(ActorListQuery(db, projection, $"""
            SELECT l."Reference", l."Status", l."EndedAt", /*terminal-mark*/ AS "TerminalRevision", l."Header", /*park-at*/ AS "ParkAt", /*park-fault*/ AS "ParkFault",
                /*park-revision*/ AS "ParkRevision", /*park-resolution*/ AS "ParkResolution", /*parent*/ AS "ParentReference",
                kernel."StoreSchema", kernel."MessageProtocol", kernel."JournalCodec", /*definitions-stamp*/ AS "DefinitionStamp",
                floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "AsOf",
                /*actor-list-ready*/ AS "SourceReady"
            FROM (VALUES (1)) stamp(id)
            LEFT JOIN "KernelStoreVersions" kernel ON kernel."Id" = {StoreVersionEntity.MarkerId}
            LEFT JOIN "FoundationActorList" l ON l."Tenant" = {tenant} AND l."Reference" = {reference}
                AND kernel."StoreSchema" = {expected.StoreSchema} AND kernel."MessageProtocol" = {expected.MessageProtocol}
                AND kernel."JournalCodec" = {expected.JournalCodec}
            """)).SingleAsync(cancellationToken);
        RequireSnapshotFormat(db, row.StoreSchema, row.MessageProtocol, row.JournalCodec, row.DefinitionStamp);
        RequireRootActorListSource(row.SourceReady);
        return row.Reference is null ? null : (ToRootListItem(row.Reference, row.Status!.Value, row.EndedAt, row.TerminalRevision,
            row.Header!, projection.TerminalMarks, row.ParkAt, row.ParkFault, row.ParkRevision, row.ParkResolution)
            with { ParentReference = row.ParentReference }, row.AsOf);
    }

    internal override async Task<RootListPage> ReadListAsync(KernelDb db, string tenant, string after, string? type, int? status,
        KeyValuePair<string, string>[] labels, long? endedBefore, bool? parked, int limit, CancellationToken cancellationToken)
    {
        var expected = db.RequiredFormat;
        var projection = ActorListProjection.Of(db);
        var encodedType = type is null ? null : DurableKeyJson.Write(type);
        var encodedLabels = DurableKeyJson.Write(labels);
        if (projection.SchemaBound)
        {
            encodedType = encodedType is null ? null : EncodeListFilter(encodedType);
            encodedLabels = EncodeListFilter(encodedLabels);
        }
        var rows = await db.Database.SqlQuery<RootListRow>(ActorListQuery(db, projection, $"""
            WITH marker AS (
                SELECT "StoreSchema", "MessageProtocol", "JournalCodec"
                FROM "KernelStoreVersions" WHERE "Id" = {StoreVersionEntity.MarkerId}
            ), readiness AS (
                SELECT /*actor-list-ready*/ AS "SourceReady"
            ), page AS (
                SELECT l."Reference", l."Status", l."EndedAt", /*terminal-mark*/ AS "TerminalRevision", l."Header", /*park-at*/ AS "ParkAt", /*park-fault*/ AS "ParkFault",
                    /*park-revision*/ AS "ParkRevision", /*park-resolution*/ AS "ParkResolution", /*parent*/ AS "ParentReference"
                FROM "FoundationActorList" l
                WHERE l."Tenant" = {tenant} AND l."Reference" > {after}
                    AND (SELECT "SourceReady" FROM readiness)
                    AND EXISTS (SELECT 1 FROM marker WHERE "StoreSchema" = {expected.StoreSchema}
                        AND "MessageProtocol" = {expected.MessageProtocol} AND "JournalCodec" = {expected.JournalCodec})
                    AND ({encodedType}::text IS NULL OR l."Type" = /*filter*/({encodedType}::text)/*filter-cast*/)
                    AND ({status}::integer IS NULL OR l."Status" = {status}::integer)
                    AND ({endedBefore}::bigint IS NULL OR l."EndedAt" < {endedBefore}::bigint)
                    AND ({parked}::boolean IS NULL OR (/*park-at*/ IS NOT NULL) = {parked}::boolean)
                    AND NOT EXISTS (SELECT 1 FROM jsonb_array_elements(/*filter*/({encodedLabels})/*filter-cast*/) criterion(entry)
                        WHERE NOT EXISTS (SELECT 1 FROM jsonb_array_elements(l."Labels") label(entry) WHERE label.entry = criterion.entry))
                ORDER BY l."Reference" LIMIT {limit}
            )
            SELECT page."Reference", page."Status", page."EndedAt", page."TerminalRevision", page."Header", page."ParkAt", page."ParkFault",
                page."ParkRevision", page."ParkResolution", page."ParentReference",
                marker."StoreSchema", marker."MessageProtocol", marker."JournalCodec", /*definitions-stamp*/ AS "DefinitionStamp",
                (SELECT "SourceReady" FROM readiness) AS "SourceReady",
                floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "AsOf"
            FROM (VALUES (1)) stamp(id) LEFT JOIN page ON true LEFT JOIN marker ON true
            ORDER BY page."Reference" COLLATE "C"
            """)).ToListAsync(cancellationToken);
        var first = rows[0];
        RequireSnapshotFormat(db, first.StoreSchema, first.MessageProtocol, first.JournalCodec, first.DefinitionStamp);
        RequireRootActorListSource(first.SourceReady);
        var items = rows.Where(row => row.Reference is not null).Select(row => ToRootListItem(row.Reference!, row.Status!.Value, row.EndedAt,
            row.TerminalRevision, row.Header!, projection.TerminalMarks, row.ParkAt, row.ParkFault, row.ParkRevision, row.ParkResolution)
            with { ParentReference = row.ParentReference }).ToArray();
        return new(items, first.AsOf);
    }

    internal override Task<byte[]?> ReadValueAsync(KernelDb db, FoundationDispatchHeader header, CreationAddress actor,
        FoundationValueReference reference, string digest, CancellationToken token) =>
        db.Database.SqlQuery<byte[]>($"""
            SELECT v."Payload" AS "Value" FROM "FoundationRootValues" v
            JOIN "FoundationRootBirths" b ON b."Actor" = v."Actor" AND b."Creation" = v."Creation"
            JOIN "Instances" i ON i."Id" = b."Actor" AND i."Partition" = b."Partition"
                AND i."FoundationReference" = b."Reference" AND i."FoundationTenant" = b."Tenant"
            WHERE b."Reference" = {header.Reference} AND b."Tenant" = {header.Tenant}
                AND v."Actor" = {actor.Id} AND v."Creation" = {actor.Creation} AND NOT i."Retired"
                AND v."Digest" = {digest} AND octet_length(v."Payload") = {reference.Length}
            """).SingleOrDefaultAsync(token);

    internal override Task<List<bool>> WriteValueAsync(KernelDb db, CreationAddress actor, string digest, byte[] payload,
        CancellationToken token) =>
        db.Database.SqlQuery<bool>($"""
            WITH proposed AS (
                SELECT {actor.Id}::text AS "Actor", {actor.Creation}::bigint AS "Creation",
                    {digest}::text AS "Digest", {payload}::bytea AS "Payload"
            ), inserted AS (
                INSERT INTO "FoundationRootValues" ("Actor", "Creation", "Digest", "Payload")
                SELECT "Actor", "Creation", "Digest", "Payload" FROM proposed
                ON CONFLICT ("Actor", "Creation", "Digest") DO NOTHING RETURNING 1
            )
            SELECT EXISTS (SELECT 1 FROM inserted) OR EXISTS (
                SELECT 1 FROM "FoundationRootValues" v JOIN proposed p ON v."Actor" = p."Actor"
                    AND v."Creation" = p."Creation" AND v."Digest" = p."Digest" AND v."Payload" = p."Payload") AS "Value"
            """).ToListAsync(token);
}

/// <summary>The SQLite root actor reads: the SQLite root runtime's snapshot reads. SQLite has no generated-root values.</summary>
internal sealed class SqliteRootActorStatements : RootActorStatements
{
    internal static readonly SqliteRootActorStatements Instance = new();

    private SqliteRootActorStatements() { }

    internal override bool IsUnreadableSchema(Exception error) => false;

    internal override bool IsRejectedSchema(Exception error) => false;

    internal override bool IsRejectedInboxSchema(Exception error) => false;

    internal override Task<(RootListItem Item, long AsOf)?> ReadActorAsync(KernelDb db, string tenant, string reference,
        CancellationToken cancellationToken) => ReadSqliteRootActorAsync(db, tenant, reference, cancellationToken);

    internal override Task<RootListPage> ReadListAsync(KernelDb db, string tenant, string after, string? type, int? status,
        KeyValuePair<string, string>[] labels, long? endedBefore, bool? parked, int limit, CancellationToken cancellationToken) =>
        ReadSqliteRootActorListAsync(db, tenant, after, type, status, labels, endedBefore, parked, limit, cancellationToken);

    internal override Task<RootInboxPage> ReadInboxAsync(KernelDb db, string tenant, string reference, long afterSeq,
        string afterOccurrence, int limit, CancellationToken cancellationToken) =>
        ReadSqliteRootInboxAsync(db, tenant, reference, afterSeq, afterOccurrence, limit, cancellationToken);

    internal override Task<byte[]?> ReadValueAsync(KernelDb db, FoundationDispatchHeader header, CreationAddress actor,
        FoundationValueReference reference, string digest, CancellationToken token) =>
        throw new NotSupportedException("The generated-root value qualification requires PostgreSQL.");

    internal override Task<List<bool>> WriteValueAsync(KernelDb db, CreationAddress actor, string digest, byte[] payload,
        CancellationToken token) =>
        throw new NotSupportedException("The generated-root value qualification requires PostgreSQL.");
}
