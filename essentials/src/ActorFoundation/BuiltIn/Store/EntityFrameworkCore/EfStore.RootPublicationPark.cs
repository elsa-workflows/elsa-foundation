using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.ParkPublicationStatements;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    /// <summary>The event that a workflow failed to publish <paramref name="Attempts"/> times.</summary>
    internal sealed record RootPublicationPark(Message Input, long Sequence, int Attempts);

    internal static async Task<bool> RequeueParkPublicationsAsync(KernelDb db, WorkerRoot root, CancellationToken token)
    {
        // The author can have just one publication reopen its current Park. This ticket has no actor inbox cohort.
        if (await ReadParkPublicationAsync(db, root, token) is not { } row) return true;
        return await ParkPublicationStatements.For(db).RequeueAsync(db, row, token) == 1;
    }

    internal static async Task<bool> AbandonParkPublicationsAsync(KernelDb db, WorkerRoot root, CancellationToken token)
    {
        if (await ReadParkPublicationAsync(db, root, token) is not { } row) return true;
        return await row.Decode().DeadLetterAuthoredAsync(db, row.Seq, row.Attempts, fromPark: true, token);
    }

    private static async Task<KeptPublication?> ReadParkPublicationAsync(KernelDb db, WorkerRoot root, CancellationToken token)
    {
        var rows = await ParkPublicationStatements.For(db).ReadKeptAsync(db, root, token);
        if (rows.Count == 0) return null;
        if (rows is not [var row]) throw PublicationShape();
        if (row.Decode().Author?.Tenant != root.Tenant) throw PublicationShape();
        return row;
    }
}
