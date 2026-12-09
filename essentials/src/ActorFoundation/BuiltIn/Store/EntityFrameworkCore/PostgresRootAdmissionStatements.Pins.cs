using Microsoft.EntityFrameworkCore;
using Npgsql;
using static Kernel.EntityFramework.PostgresRootAdmission;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmissionStatements
{
    // "prove" takes the catalog proof in this transaction whatever the process has proved before: the node heartbeat
    // and the take ask for it.
    internal static Task PinRootNamespaceAsync(KernelDb db, CancellationToken token, bool writesJournal = false,
        bool genericPlans = false, bool prove = false) => PinRootNamespaceAsync(db, false, token, writesJournal, genericPlans, prove);

    internal static async Task<uint?> PinRootCommitNamespaceAsync(KernelDb db, bool writesJournal, CancellationToken token) =>
        (await PinRootNamespaceAsync(db, loadIssuer: false, token, writesJournal))?.Marker;

    internal static async Task<((uint Marker, uint Namespace, long Table) Physical, byte[] Key)> PinSharedInlineCommitSourceAsync(
        KernelDb db, bool writesJournal, CancellationToken token)
    {
        if (!db.UsesRootParkOpening || !db.UsesRootPreparedStarts || !db.UsesRootLiveEventWaits || !db.UsesRootStableBody)
            throw new StoreFormatException("The first-turn checkpoint requires the prepared stable PostgreSQL root profile.");
        try
        {
            var pin = await PinRootParkSourcesAsync(db, loadIssuer: true, writesJournal, token, pinInlinePreparation: true);
            return ((pin.Marker, pin.Namespace, pin.PreparedTable!.Value), pin.Issuer!.Key);
        }
        catch (PostgresException error) when (IsUnavailableSelectedSchema(error))
        {
            throw new StoreFormatException("The qualified first-turn PostgreSQL root source is unreadable.", error);
        }
    }

    internal static Task<uint> PinRetentionPolicySourceAsync(KernelDb db, CancellationToken token)
    {
        var pin = new NpgsqlBatchCommand("""
            SELECT v.tableoid,
                pg_catalog.set_config('search_path', 'pg_catalog,' || pg_catalog.quote_ident(ns.nspname) || ',pg_temp', true)
            FROM "KernelStoreVersions" v
            JOIN pg_catalog.pg_class marker ON marker.oid = v.tableoid
            JOIN pg_catalog.pg_namespace ns ON ns.oid = marker.relnamespace
            WHERE v."Id" = $1
            """);
        pin.Parameters.Add(new NpgsqlParameter<int> { TypedValue = StoreVersionEntity.MarkerId });
        return ReadGuardedAdmissionAsync<uint>(db, [pin], async (reader, marker, ct) =>
        {
            if (!await reader.ReadAsync(ct) || reader.GetFieldValue<uint>(0) != marker)
                throw new StoreFormatException("The retention policy's physical store changed.");
            return marker;
        }, token);
    }

    internal static async Task<uint> PinPlaybackReadSourcesAsync(KernelDb db, CancellationToken token) =>
        (await PinRootNamespaceAsync(db, false, token, writesJournal: true))?.Marker
            ?? throw new StoreFormatException("Playback requires a qualified physical root source.");

    // A statement that takes its rows as an array parameter and seeks each by key has one good plan, whatever the array
    // holds. PostgreSQL still costs a plan by the array it is given: a short array always beats the generic plan, so a
    // prepared statement of this kind is planned again on every call. A transaction whose work is such statements asks
    // for generic plans. The setting ends with the transaction. It is not for transactions in general: a generic plan
    // cannot use a partial index whose predicate names a constant that the statement passes as a parameter. A store
    // without the Park sources pins another way and does not take the request.
    internal const string GenericPlans = "pg_catalog.set_config('plan_cache_mode', 'force_generic_plan', true)";

    internal static async Task<PinnedRootSource?> PinRootNamespaceAsync(KernelDb db, bool loadIssuer, CancellationToken token,
        bool writesJournal = false, bool genericPlans = false, bool prove = false)
    {
        EfStore.RefuseSqliteShippedRuntime(db);
        try
        {
            if (db.UsesRootParkOpening)
                return await PinRootParkSourcesAsync(db, loadIssuer, (writesJournal || prove) && db.UsesRootSequencedJournal, token,
                    genericPlans: genericPlans, prove: prove);
            await PinRootSourceAsync(db, token);
            return null;
        }
        catch (PostgresException error) when (IsUnavailableSelectedSchema(error))
        {
            throw new StoreFormatException("The qualified root store schema is unreadable.", error);
        }
    }

    private static async Task PinRootSourceAsync(KernelDb db, CancellationToken token)
    {
        var namespaceQuery = new NpgsqlBatchCommand("""
            SELECT ns.nspname
            FROM "KernelStoreVersions" v
            JOIN pg_catalog.pg_class c ON c.oid = v.tableoid
            JOIN pg_catalog.pg_namespace ns ON ns.oid = c.relnamespace
            WHERE v."Id" = $1
            """);
        namespaceQuery.Parameters.Add(new NpgsqlParameter<int> { TypedValue = StoreVersionEntity.MarkerId });
        var source = await ReadGuardedAdmissionAsync(db, namespaceQuery, static reader => reader.GetString(0), token)
            ?? throw new StoreFormatException("The kernel store version marker schema is unreadable.");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            SELECT pg_catalog.set_config('search_path', 'pg_catalog,' || pg_catalog.quote_ident({source}) || ',pg_temp', true)
            """, token);
        await db.Database.ExecuteSqlRawAsync("""
            LOCK TABLE "FoundationRootIssuer", "FoundationRootBirths", "Instances", "FoundationOperatorReceipts", "Messages"
            IN ACCESS SHARE MODE
            """, token);
        if (db.UsesRootRetirement)
            await db.Database.ExecuteSqlRawAsync("""
                LOCK TABLE "Partitions", "Nodes", "Journal", "Subscriptions", "FoundationDirectReceipts", "FoundationActorList",
                    "FoundationRootReceipts" IN ACCESS SHARE MODE
                """, token);
        var sameSchema = await db.Database.SqlQuery<bool>($"""
            SELECT count(*) = {(db.UsesRootRetirement ? 13 : 6)} AS "Value"
            FROM (VALUES ('"KernelStoreVersions"'), ('"FoundationRootIssuer"'), ('"FoundationRootBirths"'),
                ('"Instances"'), ('"FoundationOperatorReceipts"'), ('"Messages"'), ('"Partitions"'), ('"Nodes"'), ('"Journal"'), ('"Subscriptions"'),
                ('"FoundationDirectReceipts"'), ('"FoundationActorList"'), ('"FoundationRootReceipts"')) required(name)
            JOIN pg_catalog.pg_class c ON c.oid = pg_catalog.to_regclass(required.name)
            JOIN pg_catalog.pg_namespace ns ON ns.oid = c.relnamespace AND ns.nspname = {source}
            WHERE {db.UsesRootRetirement} OR required.name NOT IN ('"Partitions"', '"Nodes"', '"Journal"', '"Subscriptions"', '"FoundationDirectReceipts"', '"FoundationActorList"', '"FoundationRootReceipts"')
            """).SingleAsync(token);
        if (!sameSchema)
            throw new StoreFormatException("Selected operator admission requires the source relations in one schema.");
    }

    internal override Task PinNamespaceAsync(KernelDb db, CancellationToken token, bool writesJournal, bool genericPlans, bool prove) =>
        PinRootNamespaceAsync(db, token, writesJournal, genericPlans, prove);

    internal override Task<uint?> PinCommitNamespaceAsync(KernelDb db, bool writesJournal, CancellationToken token) =>
        PinRootCommitNamespaceAsync(db, writesJournal, token);

    internal override Task<((uint Marker, uint Namespace, long Table) Physical, byte[] Key)> PinSharedInlineSourceAsync(KernelDb db,
        bool writesJournal, CancellationToken token) => PinSharedInlineCommitSourceAsync(db, writesJournal, token);

    internal override Task<uint> PinPlaybackSourcesAsync(KernelDb db, CancellationToken token) => PinPlaybackReadSourcesAsync(db, token);

    internal override Task UseGenericPlansAsync(KernelDb db, CancellationToken token) =>
        db.Database.ExecuteSqlRawAsync("SELECT " + GenericPlans, token);
}
