using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Microsoft.EntityFrameworkCore;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Seed physical messages for the parked actor tests with the provider's own mapping and encoders.</summary>
public static class ParkedOperatorRows
{
    public const short Consumed = (short)ParkKeepReason.Consumed;
    public const short Arrived = (short)ParkKeepReason.Arrived;
    public const short Selected = (short)ParkKeepReason.Selected;
    public const string JobDeadline = Kinds.JobDeadline;

    public static InboxKey Deadline(string actor, string key, long generation, long due) =>
        RootJobTicket.Deadline(actor, key, generation, due).InboxKey;

    public static (string Key, long Generation)[] Jobs(string? jobs) =>
        [.. JobRegistry.Read(jobs).Select(job => (job.Key, job.Generation))];

    public static Message EncodeSelf(StoreProbe store, string actor, long revision, int ordinal, string kind, long? due) =>
        SelfRows.Encode(store.Physical.RootSelfIssuer, actor, revision, ordinal, store.SelfSend(actor, revision, ordinal, kind, null, due));

    public static Message Decode(MessageEntity row, string reference) => OperatorRows.Decode(row, reference);

    public static bool ThenDeletes(MessageEntity row, string reference) => Decode(row, reference).Operator?.RootThenDelete == true;

    public static bool NamesParkToClear(MessageEntity row, string reference) =>
        Decode(row, reference).Operator is { RootParkClear: true, RootParkMark: not null };

    // Keeps one more arrival on a parked root under each id. They are copies of an arrival that it keeps, or of the first message in "from".
    // The full mapping supplies the generated sequence and kept flag. The worker's message view omits the flag.
    public static async Task CopyKeptAsync(ActorDb db, string actor, IReadOnlyList<string> ids,
        Func<string?, int, (string? Start, string? Payload)>? change = null, bool useAnyOrdinary = false)
    {
        await using var engine = db.OpenActorContext();
        var rows = engine.Set<StoredMessage>().AsNoTracking();
        var source = await (useAnyOrdinary
            ? rows.Where(row => row.InboxScope == InboxKey.OccurrenceScope && row.Kind == "ordinary")
            : rows.Where(row => row.Target == actor && row.KeptBy == Arrived)).OrderBy(row => row.Seq).FirstAsync();
        engine.AddRange(ids.Select((id, n) =>
        {
            var copy = new StoredMessage
            {
                InboxScope = source.InboxScope, Id = id, Partition = new InstanceRef(actor).Partition, Target = actor, Kind = source.Kind,
                Start = source.Start, Payload = source.Payload, Due = source.Due, KeepUntil = source.KeepUntil, Done = true,
                KeptBy = Arrived
            };
            if (change is not null) (copy.Start, copy.Payload) = change(copy.Start, n);
            return copy;
        }));
        await engine.SaveChangesAsync();
    }

    public static async Task AddUnrelatedAsync(ActorDb db, string target, int partition, long due, int count, CancellationToken token)
    {
        await using var engine = db.OpenActorContext();
        engine.AddRange(Enumerable.Range(1, count).Select(number => new StoredMessage
        {
            Id = "unrelated-" + number, Partition = partition, Target = target, Kind = "ordinary", Due = due
        }));
        await engine.SaveChangesAsync(token);
    }
}
