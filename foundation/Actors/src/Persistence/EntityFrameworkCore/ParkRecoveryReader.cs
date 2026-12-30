using Elsa.Actors.Durable;
using Elsa.Actors.Storage;
using Elsa.Actors.Admissions;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;
using System.Text.Json;
using RecoverMode = Elsa.Actors.Core.RecoverMode;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;
using Sql = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.ActorMappings;
namespace Elsa.Actors.Persistence.EntityFrameworkCore;

internal sealed class ParkRecoveryReader(DbContext engine, StoredActor workflow)
{
    private const long RootSelfScope = -5;
    private const long PublicEventScope = -1;
    private IQueryable<StoredMessage> Messages { get; } = engine.Set<StoredMessage>()
        .Where(row => row.Partition == workflow.Partition && row.Target == workflow.Id && row.EventMatch == null);
    private IQueryable<StoredMessage> Kept => Messages.Where(row => row.Done && row.KeptBy != null &&
        (row.InboxScope == InboxKey.OccurrenceScope || row.InboxScope == RootSelfScope));
    private static readonly Expression<Func<StoredMessage, long>> StoredSize = row => (long)Sql.ByteCount(row.Id) +
        Sql.ByteCount(row.Kind) + Sql.ByteCount(row.Start ?? "") + Sql.ByteCount(row.Payload ?? "");

    private FoundationParkMark? Mark => workflow is { ParkAt: { } at, ParkRevision: { } revision } ? new(revision, at) : null;

    internal static async Task<bool> CanRecoverAsync(DbContext engine, string tenant, string reference, FoundationParkMark mark, RecoverMode mode,
        CancellationToken token)
    {
        return await FindAsync(engine, tenant, reference, mark, token) is { } park && (await ReadPageAsync(park.Arrived, token)).Fits &&
            mode switch
            {
                RecoverMode.Retry => await park.ReadFailedDeliveryAsync(token) is not null,
                RecoverMode.Resume => await park.CanGoOnAsync(token),
                _ => false
            };
    }

    private static async Task<ParkRecoveryReader?> FindAsync(DbContext engine, string tenant, string reference, FoundationParkMark mark,
        CancellationToken token)
    {
        var birth = await engine.Set<RootBirthEntity>().Where(row => row.Tenant == tenant && row.Reference == reference)
            .Select(row => new { row.Actor, row.Partition }).SingleOrDefaultAsync(token);
        if (birth is null || await ReadAsync(engine, birth.Actor, birth.Partition, token) is not { } workflow) return null;
        var park = new ParkRecoveryReader(engine, workflow);
        return park.Mark == mark ? park : null;
    }

    private static Task<StoredActor?> ReadAsync(DbContext engine, string actor, int partition, CancellationToken token) =>
        engine.Set<StoredActor>().Where(row => row.Id == actor && row.Partition == partition && !row.Retired)
            .Select(row => new StoredActor
            {
                Id = row.Id, Partition = row.Partition, Reference = row.Reference, Parent = row.Parent, Revision = row.Revision, Suspended = row.Suspended,
                Jobs = row.Jobs, Children = row.Children, CustomHandles = row.CustomHandles, ParkAt = row.ParkAt, ParkRevision = row.ParkRevision,
                ParkJobResult = row.ParkJobResult, ParkClearing = row.ParkClearing, ParkCleared = row.ParkCleared
            })
            .SingleOrDefaultAsync(token);

    private IQueryable<StoredMessage> Arrived => Kept.Where(row => row.KeptBy == (short)ParkKeepReason.Arrived);

    private static async Task<FoundationParkPage> ReadPageAsync(IQueryable<StoredMessage> kept, CancellationToken token)
    {
        var page = await BoundedPage.MeasureAsync(kept.OrderBy(row => row.Seq).Select(StoredSize), ParkLimits.PageRows, ParkRecoveryCredit.LimitBytes,
            token);
        return new(page.Rows, page.Bytes, page.Complete);
    }

    private async Task<bool> CanGoOnAsync(CancellationToken token) =>
        !workflow.Suspended && workflow.ParkClearing is null &&
        await engine.Set<StoredActor>().AnyAsync(row => row.Id == workflow.Id && row.Partition == workflow.Partition && row.StateWire != null, token);

    private async Task<FoundationFailedParkDelivery?> ReadFailedDeliveryAsync(CancellationToken token)
    {
        if (workflow.Suspended || workflow.ParkClearing is not null) return null;
        var failed = await Messages.Where(row => row.Done && row.KeptBy == (short)ParkKeepReason.Consumed).Take(2).AsNoTracking().ToListAsync(token);
        if (failed is not [{ ReplyTo: null } row]) return null;

        // What the workflow sent to itself (its failed start too), the result of its job, and what its parent or child sent can always be delivered again.
        var isFromOutside = row.InboxScope == InboxKey.OccurrenceScope && row.Sender is null;
        var direct = isFromOutside ? InspectDirect(row) : null;
        if (isFromOutside && direct is null || row.InboxScope == PublicEventScope) return null;
        // The operator's command carries this digest, so that it cannot deliver another message than the one the operator saw.
        var proof = FoundationRootCreator.OperationDigest(DurableKeyJson.Write(new
        {
            row.Id, row.InboxScope, row.Seq, row.Kind, row.Start, row.Payload, row.Sender, row.Due, row.KeepUntil, row.Target
        }));
        return new(row.Id, row.InboxScope, proof, direct?.EventWait?.Key, direct?.EventWait?.Wait, direct?.Operation);
    }

    /// <summary>The header of a message from outside that can be delivered again, or null when this one can't.</summary>
    private RootAdmissionWire.StoredDirect? InspectDirect(StoredMessage row)
    {
        if (row is not { Start: { } header, Sender: null, KeepUntil: not null } || DirectRows.IsHeld(header) ||
            !DirectRows.IsDirect(header)) return null;
        try
        {
            var direct = DirectRows.InspectReplayable(header, workflow.Reference!, row.Id, row.Kind, row.Due);
            return direct.ScheduleControl is null ? direct : null;
        }
        catch (Exception error) when (error is StoreException or JsonException)
        {
            // The workflow can still be resumed without it.
            return null;
        }
    }
}
