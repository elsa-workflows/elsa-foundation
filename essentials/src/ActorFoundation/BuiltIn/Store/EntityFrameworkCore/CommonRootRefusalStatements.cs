using System.Runtime.CompilerServices;
using Kernel.Durable;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

/// <summary>
/// The refusal statements PostgreSQL and SQLite share. Each engine supplies its clock, its row lock and its
/// creator decoding.
/// </summary>
internal abstract class CommonRootRefusalStatements : RootRefusalStatements
{
    internal override Task<MessageEntity?> ReadRefusedAsync(KernelDb db, EfStore.WorkerRoot root, InboxKey key,
        CancellationToken token) =>
        db.Messages.FromSqlInterpolated(Bind("""SELECT m.* FROM "elsa_engine_message" m""", LockRow, root, key))
            .AsNoTracking().SingleOrDefaultAsync(token);

    internal override Task<int> SettleAsync(KernelDb db, EfStore.WorkerRoot root, InboxKey key, bool keep,
        CancellationToken token)
    {
        var settle = !keep
            ? """DELETE FROM "elsa_engine_message" AS m"""
            : """UPDATE "elsa_engine_message" AS m SET "Done" = true, "Payload" = NULL, "Start" = NULL, "ReplyTo" = NULL""";
        return db.Database.ExecuteSqlInterpolatedAsync(Bind(settle, "", root, key), token);
    }

    /// <summary>The database clock in Unix milliseconds.</summary>
    private protected abstract string Clock { get; }

    /// <summary>The suffix that holds the read row until the transaction ends.</summary>
    private protected abstract string LockRow { get; }

    private FormattableString Bind(string statement, string suffix, EfStore.WorkerRoot root, InboxKey key)
    {
        var beforeFirstCheckpoint = key.Scope != 0 ? "" : """
            AND NOT EXISTS (SELECT 1 FROM "elsa_engine_actor" i WHERE i."Id" = m."Target" AND i."Partition" = m."Partition")
            """;
        var sql = $$"""
            {{statement}}
            WHERE m."Id" = {0} AND m."InboxScope" = {1} AND m."Target" = {2} AND m."Partition" = {3}
                AND NOT m."Done" AND m."EventMatch" IS NULL AND m."Due" <= {{Clock}}
                AND EXISTS (SELECT 1 FROM "elsa_engine_root" b WHERE b."Actor" = m."Target"
                    AND b."Partition" = m."Partition" AND b."Tenant" = {4} AND b."Reference" = {5}
                    AND b."Creation" = 1 AND b."Fingerprint" = {6} AND (m."InboxScope" <> 0 OR b."Creator" = m."Id"))
                {{beforeFirstCheckpoint}}
            {{suffix}}
            """;
        return FormattableStringFactory.Create(sql, key.Id, key.Scope, root.Actor, root.Partition, root.Tenant, root.Reference, root.Fingerprint);
    }
}

/// <summary>
/// The PostgreSQL refusal statements: the shared text, the PostgreSQL clock and a row lock.
/// </summary>
internal sealed class PostgresRootRefusalStatements : CommonRootRefusalStatements
{
    internal static readonly PostgresRootRefusalStatements Instance = new();

    private PostgresRootRefusalStatements() { }

    internal override Message DecodeCreator(MessageEntity row, bool children) => PostgresRootAdmission.DecodeCreator(row, children);

    private protected override string Clock => EfStore.RootClockMilliseconds;

    private protected override string LockRow => "FOR UPDATE OF m";
}

/// <summary>The SQLite refusal statements: the shared text and the SQLite clock.</summary>
internal sealed class SqliteRootRefusalStatements : CommonRootRefusalStatements
{
    internal static readonly SqliteRootRefusalStatements Instance = new();

    private SqliteRootRefusalStatements() { }

    internal override Message DecodeCreator(MessageEntity row, bool children) => EfStore.DecodeSqliteCreator(row, children);

    private protected override string Clock => SqliteCommitDialect.MillisecondClock;

    private protected override string LockRow => "";
}
