using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    // The bounded terminal handle is canonical ASCII, so SQLite can derive its exact occurrence key.
    private const string SqliteChildNoticePath = "/child/notice/";

    private sealed record SqliteEndedChildRegistry(long Revision, string? Children);

    // Removes the children whose final notice is among the selected inputs. The caller deletes exactly those inputs in the same
    // transaction or rolls back, so a removed child never leaves its notice behind.
    private static async Task<bool> CloseSqliteEndedChildRegistryAsync(KernelDb db, WorkerRoot root, Message[] selected,
        CancellationToken token)
    {
        var notices = selected.Where(input => input.FoundationRootChildNotice && input.Read<FoundationChildNotice>().Final).ToArray();
        if (notices.Length == 0) return true;
        var actor = await db.Database.SqlQuery<SqliteEndedChildRegistry>($"""
            SELECT "Revision", "Children" FROM "elsa_engine_actor" WHERE "Id" = {root.Actor} AND "Partition" = {root.Partition}
                AND "Tenant" = {root.Tenant} AND "Reference" = {root.Reference}
                AND NOT "Retired" AND "TerminalRevision" = "Revision"
            """).SingleOrDefaultAsync(token);
        if (actor is null) return false;

        var registry = ChildRegistry.Read(actor.Children);
        var removed = notices.Count(notice => registry.Remove(new(notice.Sender!, notice.SenderCreation)));
        return removed == 0 || await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE "elsa_engine_actor" SET "Children" = {ChildRegistry.Write(registry)}
            WHERE "Id" = {root.Actor} AND "Partition" = {root.Partition} AND "Revision" = {actor.Revision}
                AND "Tenant" = {root.Tenant} AND "Reference" = {root.Reference}
                AND "Children" IS {actor.Children} AND NOT "Retired" AND "TerminalRevision" = "Revision"
            """, token) == 1;
    }

    private static async Task<bool> DeleteSqliteRootChildInputsAsync(KernelDb db, CreationAddress actor, int home, string[] ids,
        CancellationToken token) => await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM "elsa_engine_message" WHERE "InboxScope" = {InboxKey.FoundationOccurrenceScope}
                AND "Id" IN (SELECT value FROM json_each({Json.Write(ids)})) AND "Target" = {actor.Id}
                AND "Partition" = {home} AND "EventMatch" IS NULL AND "KeepUntil" IS NULL AND NOT "Done"
            """, token) == ids.Length;
}
