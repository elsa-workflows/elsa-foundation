using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootCheckpointStatements
{
    // A job completion takes its original row, independently of the ordinary input FIFO.
    internal static async Task<bool> ConsumeRootJobAsync(KernelDb db, CreationAddress actor, Message original, CancellationToken token)
    {
        if (!db.UsesRootJobProtocol || !original.HasIssuedTicket) return false;
        var id = EfStore.StoredJobId(original.InboxKey);
        var home = new InstanceRef(actor.Id).Partition;
        var rows = await db.Messages.FromSqlInterpolated($"""
            SELECT * FROM "Messages" WHERE "InboxScope" = {EfStore.RootJobScope} AND "Id" = {id}
                AND "Target" = {actor.Id} AND "Partition" = {home} AND NOT "Done" FOR UPDATE
            """).AsNoTracking().ToListAsync(token);
        if (rows is not [var stored] || EfStore.DecodeRootJob(stored) != original.WithoutTicketAuthority()) return false;
        return await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "Messages" WHERE "InboxScope" = {EfStore.RootJobScope} AND "Id" = {id}
                AND "Target" = {actor.Id} AND "Partition" = {home} AND NOT "Done"
            """, token) == 1;
    }
}
