using Kernel.Durable;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

internal sealed partial class SqliteRootAdmission
{
    // SQLite has one writer. An attempt that writes holds the store from its first read, so nothing here locks. A busy node only reads.
    private abstract class TargetTransaction(KernelDb db, long now) : IRootTargetTransaction
    {
        private protected KernelDb Database => db;
        private protected long Now => now;

        public Task<long> ReadClockAsync(CancellationToken token) => Task.FromResult(now);

        public Task<CreationAddress?> FindRootAsync(string tenant, string reference, bool exclusive, CancellationToken token) =>
            db.Database.SqlQuery<CreationAddress>($"""
                SELECT "Actor" AS "Id", "Creation" FROM "elsa_engine_root"
                WHERE "Tenant" = {tenant} AND "Reference" = {reference} AND "Creation" = 1
                """).SingleOrDefaultAsync(token);

        public async Task<RootTarget?> LockTargetAsync(CreationAddress root, string tenant, string reference, bool withHeader,
            CancellationToken token) =>
            (await db.Database.SqlQuery<RootTargetRow>($"""
                SELECT "Status", "Suspended", "TerminalRevision", "TerminalAt",
                    "ParkRevision", "ParkAt",
                    "ParkClearing" IS NOT NULL AS "Clearing", CASE WHEN {withHeader} THEN "Header" END AS "Header"
                FROM "elsa_engine_actor"
                WHERE "Id" = {root.Id} AND "Partition" = {new InstanceRef(root.Id).Partition}
                    AND "Tenant" = {tenant} AND "Reference" = {reference} AND NOT "Retired"
                """).SingleOrDefaultAsync(token))?.Read();

        public Task<bool> LockPendingCreatorAsync(string reference, CancellationToken token) =>
            db.Database.SqlQuery<bool>($"""
                SELECT EXISTS (SELECT 1 FROM "elsa_engine_root" b
                    JOIN "elsa_engine_message" m ON m."Id" = b."Creator" AND m."InboxScope" = 0 AND m."Target" = b."Actor" AND m."Partition" = b."Partition"
                    WHERE b."Reference" = {reference} AND NOT m."Done") AS "Value"
                """).SingleAsync(token);

        public Task EnqueueAsync(InboxRow row, CancellationToken token) =>
            SqliteRootAdmission.EnqueueAsync(db, row.Target, row.Partition, row.Id, InboxKey.FoundationOccurrenceScope, row.Kind, row.Header,
                row.Payload, row.Due, row.KeepUntil, row.ReplyTo, token);
    }
}
