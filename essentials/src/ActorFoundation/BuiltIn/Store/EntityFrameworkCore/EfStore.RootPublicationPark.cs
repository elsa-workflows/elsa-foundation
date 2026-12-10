using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.ParkPublicationStatements;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal sealed record RootPublicationPark(Message Input, long Sequence, int Attempts)
    {
        internal async Task<bool> KeepAsync(KernelDb db, WorkerRoot root, CancellationToken token)
        {
            if (!db.UsesRootPagedPublicEvents) return false;
            var row = await db.Messages.AsNoTracking().SingleOrDefaultAsync(message =>
                message.Id == Input.Id && message.InboxScope == RootPublicEventTicket.Scope && message.Kind == Kinds.Publish &&
                message.Target == root.Actor && message.Partition == root.Partition && message.Seq == Sequence &&
                message.Attempts == Attempts && !message.Done, token);
            if (row is null || !Input.HasIssuedTicket ||
                RootPublicEventTicket.Decode(row).ToMessage().WithoutTicketAuthority() != Input.WithoutTicketAuthority()) return false;
            return await ParkPublicationStatements.For(db).KeepAsync(db, root, row.Id, Sequence, Attempts, token) == 1;
        }
    }

    internal static async Task<bool> RequeueParkPublicationsAsync(KernelDb db, WorkerRoot root, CancellationToken token)
    {
        if (!db.UsesRootPagedPublicEvents) return true;
        var bind = await PinParkPublicationSourceAsync(db, token);
        // The author can have just one publication reopen its current Park. This ticket has no actor inbox cohort.
        if (await ReadParkPublicationAsync(db, root, bind, token) is not { } row) return true;
        return await ParkPublicationStatements.For(db).RequeueAsync(db, row, bind, token) == 1;
    }

    internal static async Task<bool> AbandonParkPublicationsAsync(KernelDb db, WorkerRoot root, CancellationToken token)
    {
        if (!db.UsesRootPagedPublicEvents) return true;
        var bind = await PinParkPublicationSourceAsync(db, token);
        if (await ReadParkPublicationAsync(db, root, bind, token) is not { } row) return true;
        return await row.Decode().DeadLetterAuthoredAsync(db, row.Seq!.Value, row.Attempts!.Value, fromPark: true, bind, token);
    }

    private static Task<Func<FormattableString, FormattableString>?> PinParkPublicationSourceAsync(KernelDb db, CancellationToken token) =>
        ParkPublicationStatements.For(db).PinSourceAsync(db, token);

    private static async Task<KeptPublication?> ReadParkPublicationAsync(KernelDb db, WorkerRoot root,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        var rows = await ParkPublicationStatements.For(db).ReadKeptAsync(db, root, bind, token);
        if (rows is not [{ SourceReady: true } row]) throw PublicationShape();
        if (row.Id is null) return null;
        if (row.Decode().Author?.Tenant != root.Tenant) throw PublicationShape();
        return row;
    }
}
