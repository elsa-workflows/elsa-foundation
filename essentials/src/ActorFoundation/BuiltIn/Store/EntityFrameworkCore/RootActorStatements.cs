using Kernel.Foundation.Hosting;
using System.Runtime.CompilerServices;
using Kernel.Durable;
using Kernel.Foundation.Contracts;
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
    /// Up to <paramref name="limit"/> of the tenant's listed roots after <paramref name="after"/> that match
    /// <paramref name="query"/>, in its order, with the read time.
    /// </summary>
    internal abstract Task<RootListPage> ReadListAsync(KernelDb db, string tenant, ActorQuery query, ActorListBookmark after, int limit,
        CancellationToken cancellationToken);

    /// <summary>
    /// Up to <paramref name="limit"/> inbox entries of the tenant's root <paramref name="reference"/> after
    /// <paramref name="afterSeq"/> and <paramref name="afterOccurrence"/>, with the read time.
    /// </summary>
    internal abstract Task<RootInboxPage> ReadInboxAsync(KernelDb db, string tenant, string reference, long afterSeq,
        string afterOccurrence, int limit, CancellationToken cancellationToken);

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
/// The PostgreSQL root actor reads: one statement each, with the store's format; and the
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

    internal override async Task<(RootListItem Item, long AsOf)?> ReadActorAsync(KernelDb db, string tenant, string reference,
        CancellationToken cancellationToken)
    {
        var expected = db.RequiredFormat;
        var row = await db.Database.SqlQuery<RootPointRow>(FormattableStringFactory.Create($$"""
            SELECT l."Reference", l."Status", l."EndedAt", l."TerminalRevision", own."Header", l."ParkAt", l."ParkFault",
                l."ParkRevision", l."ParkResolution", parent."Reference" AS "ParentReference",
                kernel."StoreSchema", kernel."MessageProtocol", kernel."JournalCodec",
                floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "AsOf"
            FROM (VALUES (1)) stamp(id)
            LEFT JOIN "elsa_engine_store_version" kernel ON kernel."Id" = {{StoreVersionEntity.MarkerId}}
            LEFT JOIN "elsa_engine_actor_list" l ON l."Tenant" = {0} AND l."Reference" = {1}
                AND kernel."StoreSchema" = {2} AND kernel."MessageProtocol" = {3} AND kernel."JournalCodec" = {4}
            {{ListedActorRows}}
            """, tenant, reference, expected.StoreSchema, expected.MessageProtocol, expected.JournalCodec)).SingleAsync(cancellationToken);
        RequireSnapshotFormat(db, row.StoreSchema, row.MessageProtocol, row.JournalCodec);
        return row.Reference is null ? null : (ToRootListItem(row.Reference, row.Status!.Value, row.EndedAt, row.TerminalRevision, row.Header!, row.ParkAt, row.ParkFault, row.ParkRevision, row.ParkResolution)
            with { ParentReference = row.ParentReference }, row.AsOf);
    }

    internal override async Task<RootListPage> ReadListAsync(KernelDb db, string tenant, ActorQuery query, ActorListBookmark after, int limit,
        CancellationToken cancellationToken)
    {
        var expected = db.RequiredFormat;
        List<object> arguments = [StoreVersionEntity.MarkerId, tenant, expected.StoreSchema, expected.MessageProtocol, expected.JournalCodec, limit];
        string Argument(object value)
        {
            arguments.Add(value);
            return FormattableString.Invariant($"{{{arguments.Count - 1}}}");
        }
        string Json(string json) => $"{Argument(EncodeListFilter(json))}::jsonb";
        var (conditions, order) = ActorListFilter.Of(query, after, Argument, type => $"l.\"Type\" = {Json(DurableKeyJson.Write(type))}",
            label => $"EXISTS (SELECT 1 FROM jsonb_array_elements(l.\"Labels\") label(entry) WHERE label.entry = {Json(DurableKeyJson.Write(label))})");
        var sql = $$"""
            WITH marker AS (
                SELECT "StoreSchema", "MessageProtocol", "JournalCodec" FROM "elsa_engine_store_version" WHERE "Id" = {0}
            ), page AS (
                SELECT l."Tenant", l."Reference", l."Status", l."EndedAt", l."TerminalRevision", l."ParkAt", l."ParkFault",
                    l."ParkRevision", l."ParkResolution", l."SortAt"
                FROM "elsa_engine_actor_list" l
                WHERE l."Tenant" = {1}
                    AND EXISTS (SELECT 1 FROM marker WHERE "StoreSchema" = {2} AND "MessageProtocol" = {3} AND "JournalCodec" = {4})
                    {{conditions}}
                ORDER BY {{order}} LIMIT {5}
            )
            SELECT l.*, own."Header", parent."Reference" AS "ParentReference", marker.*,
                floor(extract(epoch from statement_timestamp()) * 1000)::bigint AS "AsOf"
            FROM (VALUES (1)) stamp(id) LEFT JOIN page l ON true LEFT JOIN marker ON true
            {{ListedActorRows}}
            ORDER BY {{order}}
            """;
        var rows = await db.Database.SqlQuery<RootListRow>(FormattableStringFactory.Create(sql, [.. arguments]))
            .ToListAsync(cancellationToken);
        var first = rows[0];
        RequireSnapshotFormat(db, first.StoreSchema, first.MessageProtocol, first.JournalCodec);
        var items = rows.Where(row => row.Reference is not null).Select(row => ToRootListItem(row.Reference!, row.Status!.Value, row.EndedAt,
            row.TerminalRevision, row.Header!, row.ParkAt, row.ParkFault, row.ParkRevision, row.ParkResolution)
            with { ParentReference = row.ParentReference, SortAt = row.SortAt ?? 0 }).ToArray();
        return new(items, first.AsOf);
    }
}

/// <summary>The SQLite root actor reads: the SQLite root runtime's snapshot reads.</summary>
internal sealed class SqliteRootActorStatements : RootActorStatements
{
    internal static readonly SqliteRootActorStatements Instance = new();

    private SqliteRootActorStatements() { }

    internal override bool IsUnreadableSchema(Exception error) => false;

    internal override bool IsRejectedSchema(Exception error) => false;

    internal override bool IsRejectedInboxSchema(Exception error) => false;

    internal override Task<(RootListItem Item, long AsOf)?> ReadActorAsync(KernelDb db, string tenant, string reference,
        CancellationToken cancellationToken) => ReadSqliteRootActorAsync(db, tenant, reference, cancellationToken);

    internal override Task<RootListPage> ReadListAsync(KernelDb db, string tenant, ActorQuery query, ActorListBookmark after, int limit,
        CancellationToken cancellationToken) => ReadSqliteRootActorListAsync(db, tenant, query, after, limit, cancellationToken);

    internal override Task<RootInboxPage> ReadInboxAsync(KernelDb db, string tenant, string reference, long afterSeq,
        string afterOccurrence, int limit, CancellationToken cancellationToken) =>
        ReadSqliteRootInboxAsync(db, tenant, reference, afterSeq, afterOccurrence, limit, cancellationToken);
}
