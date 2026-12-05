using System.Runtime.CompilerServices;
using Kernel.Durable;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The refusal statements PostgreSQL and SQLite share. Each engine supplies its clock, its source checks, its row lock and its
/// creator decoding.
/// </summary>
internal abstract class CommonRootRefusalStatements : RootRefusalStatements
{
    internal override Task<MessageEntity?> ReadRefusedAsync(KernelDb db, EfStore.WorkerRoot root, InboxKey key, uint? marker,
        CancellationToken token) =>
        db.Messages.FromSqlInterpolated(Bind("""SELECT m.* FROM "Messages" m""", LockRow, root, key, marker))
            .AsNoTracking().SingleOrDefaultAsync(token);

    internal override Task<int> SettleAsync(KernelDb db, EfStore.WorkerRoot root, InboxKey key, uint? marker, bool keep,
        CancellationToken token)
    {
        var settle = !keep
            ? """DELETE FROM "Messages" AS m"""
            : """UPDATE "Messages" AS m SET "Done" = true, "Payload" = NULL, "Start" = NULL, "ReplyTo" = NULL""";
        return db.Database.ExecuteSqlInterpolatedAsync(Bind(settle, "", root, key, marker), token);
    }

    /// <summary>The database clock in Unix milliseconds.</summary>
    private protected abstract string Clock { get; }

    /// <summary>The check that the message row <c>m</c> comes from the marked source, with the marker as <c>{7}</c>.</summary>
    private protected abstract string MessageSource { get; }

    /// <summary>The check that the birth row <c>b</c> comes from the marked source, with the marker as <c>{7}</c>.</summary>
    private protected abstract string BirthSource { get; }

    /// <summary>The suffix that holds the read row until the transaction ends.</summary>
    private protected abstract string LockRow { get; }

    /// <summary>The statement parameters: the shared ones, and the marker where the engine binds it.</summary>
    private protected abstract object[] Arguments(object[] shared, uint? marker);

    private FormattableString Bind(string statement, string suffix, EfStore.WorkerRoot root, InboxKey key, uint? marker)
    {
        var beforeFirstCheckpoint = key.Scope != 0 ? "" : """
            AND NOT EXISTS (SELECT 1 FROM "Instances" i WHERE i."Id" = m."Target" AND i."Partition" = m."Partition")
            """;
        var sql = $$"""
            {{statement}}
            WHERE m."Id" = {0} AND m."InboxScope" = {1} AND m."Target" = {2} AND m."Partition" = {3}
                AND NOT m."Done" AND m."EventMatch" IS NULL AND m."Due" <= {{Clock}} {{MessageSource}}
                AND EXISTS (SELECT 1 FROM "FoundationRootBirths" b WHERE b."Actor" = m."Target"
                    AND b."Partition" = m."Partition" AND b."Tenant" = {4} AND b."Reference" = {5}
                    AND b."Creation" = 1 AND b."Fingerprint" = {6} AND (m."InboxScope" <> 0 OR b."Creator" = m."Id") {{BirthSource}})
                {{beforeFirstCheckpoint}}
            {{suffix}}
            """;
        object[] args = [key.Id, key.Scope, root.Actor, root.Partition, root.Tenant, root.Reference, root.Fingerprint];
        return FormattableStringFactory.Create(sql, Arguments(args, marker));
    }
}

/// <summary>
/// The PostgreSQL refusal statements: the shared text bound to the marked schema, the PostgreSQL clock and a row lock.
/// </summary>
internal sealed class PostgresRootRefusalStatements : CommonRootRefusalStatements
{
    internal static readonly PostgresRootRefusalStatements Instance = new();

    private PostgresRootRefusalStatements() { }

    internal override bool BindsMarker => true;

    internal override Message DecodeCreator(MessageEntity row, bool children) => PostgresRootAdmission.DecodeCreator(row, children);

    private protected override string Clock => EfStore.RootClockMilliseconds;

    private protected override string MessageSource => """
        AND EXISTS (SELECT 1 FROM pg_catalog.pg_class marker
            JOIN pg_catalog.pg_class inbox ON inbox.oid = m.tableoid AND inbox.relnamespace = marker.relnamespace
            JOIN pg_catalog.pg_class checkpoints ON checkpoints.oid = pg_catalog.to_regclass('"Instances"')
                AND checkpoints.relnamespace = marker.relnamespace
            WHERE marker.oid::bigint = {7} AND marker.oid = pg_catalog.to_regclass('"KernelStoreVersions"'))
        """;

    private protected override string BirthSource => """
        AND EXISTS (SELECT 1 FROM pg_catalog.pg_class marker
            JOIN pg_catalog.pg_class births ON births.oid = b.tableoid AND births.relnamespace = marker.relnamespace
            WHERE marker.oid::bigint = {7} AND marker.oid = pg_catalog.to_regclass('"KernelStoreVersions"'))
        """;

    private protected override string LockRow => "FOR UPDATE OF m";

    private protected override object[] Arguments(object[] shared, uint? marker) => [.. shared, (long)marker!.Value];
}

/// <summary>The SQLite refusal statements: the shared text on the one SQLite source and the SQLite clock.</summary>
internal sealed class SqliteRootRefusalStatements : CommonRootRefusalStatements
{
    internal static readonly SqliteRootRefusalStatements Instance = new();

    private SqliteRootRefusalStatements() { }

    internal override bool BindsMarker => false;

    internal override Message DecodeCreator(MessageEntity row, bool children) => EfStore.DecodeSqliteCreator(row, children);

    private protected override string Clock => SqliteCommitDialect.MillisecondClock;

    private protected override string MessageSource => "";

    private protected override string BirthSource => "";

    private protected override string LockRow => "";

    private protected override object[] Arguments(object[] shared, uint? marker) => shared;
}
