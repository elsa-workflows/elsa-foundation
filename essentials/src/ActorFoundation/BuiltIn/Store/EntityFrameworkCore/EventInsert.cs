using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

// Accepts an event match once. The text retains the exact tuple including boundaries. A negative scope is its
// physical row handle within one wire ID. An unequal tuple never deduplicates.
internal static class EventInsert
{
    internal static byte[]? Bytes(string? match) => match is null ? null : System.Text.Encoding.UTF8.GetBytes(match);

    private const string Columns = """
        "Id","InboxScope","EventMatch","Partition","Target","Kind","Payload","Start","Due","Seen","Attempts","Trial","KeepUntil","Done","ReplyTo"
        """;
    internal const string InstallMySql = """
        CREATE PROCEDURE kernel_insert_event(IN wire VARCHAR(255), IN match_data LONGBLOB, IN part INT, IN target_id TEXT,
            IN kind_name TEXT, IN body_data LONGTEXT, IN spec_data LONGTEXT, IN keep_time BIGINT, IN reply_to TEXT)
        BEGIN
            DECLARE slot BIGINT;
            DECLARE existing BIGINT;
            DECLARE wrote INT DEFAULT 0;
            DECLARE dest TEXT;
            DECLARE EXIT HANDLER FOR SQLEXCEPTION BEGIN ROLLBACK; RESIGNAL; END;
            -- Per-wire serialization is explicit. READ COMMITTED avoids InnoDB next-key conflicts
            -- between distinct registrations inserting intervals of the same composite inbox index.
            SET TRANSACTION ISOLATION LEVEL READ COMMITTED;
            START TRANSACTION;
            -- Weight the same fixed-width wire under the column collation so equivalent keys share a stripe.
            SELECT Bucket INTO existing FROM EventInsertLocks WHERE Bucket=MOD(CRC32(WEIGHT_STRING(wire AS CHAR(255))),64) FOR UPDATE;
            SELECT LEAST(-1,COALESCE(MIN(InboxScope),-1))-1 INTO slot FROM Messages
                WHERE Id=wire AND InboxScope <= -2;
            SELECT MAX(Target) INTO dest FROM Messages WHERE Id=wire AND EventMatch=match_data;
            IF dest IS NULL THEN
                SET dest=target_id;
                INSERT INTO Messages
        """ + " (" + Columns + ") " + """
                VALUES (wire,slot,match_data,part,dest,kind_name,body_data,spec_data,0,0,0,0,keep_time,0,reply_to);
                SET wrote=1;
            END IF;
            COMMIT;
            SELECT wrote AS Added, dest AS Target;
        END
        """;

    private const string SqlServer = """
        SET XACT_ABORT ON;
        BEGIN TRANSACTION;
        DECLARE @slot bigint, @inserted int = 0, @lock int, @target nvarchar(max);
        -- CHECKSUM uses the wire column's database collation. Sharing a lock never makes two tuples equal.
        DECLARE @resource nvarchar(64) = CONCAT('kernel-event:',CHECKSUM(CAST({0} AS nvarchar(450)) COLLATE DATABASE_DEFAULT));
        EXEC @lock = sys.sp_getapplock @Resource=@resource,@LockMode='Exclusive',@LockOwner='Transaction';
        IF @lock < 0 THROW 51001, 'Failed to acquire event match lock.', 1;
        SELECT @slot = COALESCE(MIN("InboxScope"), -1) - 1 FROM "Messages"
            WHERE "Id"={0} AND "InboxScope" <= -2;
        SELECT @target="Target" FROM "Messages" WHERE "Id"={0} AND "EventMatch"={1};
        IF @target IS NULL
        BEGIN
            SET @target={3};
            INSERT INTO "Messages"
        """ + " (" + Columns + ") " + """
            VALUES ({0},@slot,{1},{2},@target,{4},{5},{6},0,0,0,0,{7},0,{8});
            SET @inserted=1;
        END
        COMMIT;
        SELECT @inserted AS "Added", @target AS "Target";
        """;

    // PostgreSQL and SQLite. A concurrent insert that took the row handle, or accepted the same match, inserts nothing here.
    private static string InsertUnlessPresent(bool sqlite) => $$"""
        INSERT INTO "Messages" ({{Columns}}{{(sqlite ? ",\"Seq\"" : "")}})
        SELECT {0},COALESCE((SELECT MIN("InboxScope") FROM "Messages" WHERE "Id"={0} AND "InboxScope" <= -2),-1)-1,
            {1},{2},{3},{4},CAST({5} AS TEXT),CAST({6} AS TEXT),0,0,0,0,CAST({7} AS BIGINT),false,CAST({8} AS TEXT)
            {{(sqlite ? """,(SELECT COALESCE(MAX("Seq"),0)+1 FROM "Messages")""" : "")}}
        WHERE NOT EXISTS (SELECT 1 FROM "Messages" WHERE "Id"={0} AND "EventMatch"={1})
        ON CONFLICT ("Id", "InboxScope") DO NOTHING
        """;

    private sealed class Accepted { public int Added { get; set; } public string Target { get; set; } = ""; }

    internal static async ValueTask<EventAcceptance> Run(KernelDb db, Engine? engine, bool postgres, MessageEntity m, CancellationToken token)
    {
        object[] args = [m.Id, m.EventMatch!, m.Partition, m.Target, m.Kind, m.Payload!, m.Start!, m.KeepUntil!, m.ReplyTo!];

        if (engine is null)
        {
            var insert = InsertUnlessPresent(sqlite: !postgres);
            while (true)
            {
                if (await db.Database.ExecuteSqlRawAsync(insert, args, token) == 1) return new(true, new(m.Target));
                if (await db.Messages.Where(row => row.Id == m.Id && row.EventMatch == m.EventMatch).Select(row => row.Target)
                        .SingleOrDefaultAsync(token) is { } target) return new(false, new(target));
                // Another match for this wire ID took the row handle first. Each such round accepts one of them.
            }
        }

        var sql = engine is MySqlEngine ? "CALL kernel_insert_event({0},{1},{2},{3},{4},{5},{6},{7},{8})" : SqlServer;
        var result = (await db.Database.SqlQueryRaw<Accepted>(sql, args).ToListAsync(token)).Single();
        return new EventAcceptance(result.Added == 1, new(result.Target));
    }
}
