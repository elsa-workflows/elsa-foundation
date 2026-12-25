using System.Numerics;
using System.Text;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using static Kernel.Foundation.Hosting.RootAdmissionWire;
using Contract = Kernel.Foundation.Contracts;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.MessageEntity;
using StoredWait = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.SubscriptionEntity;

namespace Kernel.EntityFramework;

/// <summary>Accepts events, and delivers them to the workflows that wait for them. The caller holds the lock of the event's key.</summary>
internal static partial class RootEventAdmission
{
    // SQL Server takes 2,100 parameters in a statement.
    private const int HeldAtOnce = 1_000;

    internal sealed record LiveWait(string Actor, string Wait, int Partition, string Reference, long Revision);

    /// <summary>
    /// The first <paramref name="limit"/> waits for <paramref name="key"/> of running workflows, without those that an operator resumed without this
    /// event. The workflows stay as they are until the transaction ends.
    /// </summary>
    private static async Task<List<LiveWait>> HoldWaitsAsync(KernelDb db, ActorFoundationDbContext engine, string tenant, string key, string eventId,
        SubscriptionPosition? after, int limit, CancellationToken token)
    {
        var digest = FoundationRootCreator.OperationDigest(eventId);
        var skipped = engine.Set<ParkSkippedEventEntity>().Where(row => row.Key == key && row.Event == digest);
        var candidates = engine.Set<StoredWait>().Where(wait => wait.Key == key);
        if (after is { } last)
            candidates = candidates.Where(wait => string.Compare(wait.Actor, last.Instance) >= 0 &&
                (wait.Actor != last.Instance || string.Compare(wait.Wait, last.Wait) > 0));
        var waits = candidates.Join(engine.Set<StoredActor>(), wait => wait.Actor, workflow => workflow.Id, (wait, workflow) => new { wait, workflow })
            .Where(row => row.workflow.Tenant == tenant && row.workflow.Status == (int)InstanceStatus.Running && !row.workflow.Retired &&
                row.workflow.ParkAt == null && row.workflow.Reference != null &&
                !skipped.Any(skip => skip.Reference == row.workflow.Reference && skip.Wait == row.wait.Wait))
            .OrderBy(row => row.wait.Actor).ThenBy(row => row.wait.Wait).Take(limit)
            .Select(row => new LiveWait(row.wait.Actor, row.wait.Wait, row.workflow.Partition, row.workflow.Reference!, row.workflow.Revision));
        while (true)
        {
            var found = await waits.ToListAsync(token);
            var held = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var actors in found.Select(wait => wait.Actor).Distinct(StringComparer.Ordinal).Chunk(HeldAtOnce))
            {
                // Repeating the last one gives a statement with one of a few lengths, which the database and EF can reuse.
                var ids = new object[BitOperations.RoundUpToPowerOf2((uint)actors.Length)];
                Array.Fill(ids, actors[^1]);
                actors.CopyTo(ids, 0);
                var names = string.Join(", ", ids.Select((_, index) => $"{{{index}}}"));
                foreach (var workflow in await EngineDialect.For(db).HoldShared<StoredActor>(engine, $"\"Id\" IN ({names})", ids)
                             .Select(row => new { row.Id, row.Revision }).ToListAsync(token))
                    held.Add(workflow.Id, workflow.Revision);
            }
            // A workflow that changed before it was held may have ended or stopped waiting. So look again.
            if (found.All(wait => held.TryGetValue(wait.Actor, out var revision) && revision == wait.Revision)) return found;
        }
    }

    /// <summary>The message that brings an event to one wait.</summary>
    internal static StoredMessage Deliver(LiveWait wait, string key, string eventId, string occurrence, (string? Text, bool Escaped) payload, long keepUntil,
        string? replyTo = null)
    {
        if (!FoundationMetadataLimits.FitsLiveWaitName(wait.Wait)) throw new StoreFormatException("A committed event wait has an invalid identity.");
        var (header, body, kind) = EncodeDirect(eventId, 1, Kinds.Event, payload, null, held: replyTo is not null, new(key, wait.Wait), eventOccurrence: occurrence);
        return new()
        {
            Id = PublicEventOccurrence(wait.Reference, occurrence, eventId, wait.Wait), InboxScope = InboxKey.FoundationOccurrenceScope, Target = wait.Actor,
            Partition = wait.Partition, Kind = kind, Start = header, Payload = body, KeepUntil = keepUntil, ReplyTo = replyTo
        };
    }

    /// <summary>How many bytes a message takes of the budget of its transaction.</summary>
    private static long ContentBytes(StoredMessage message) => Encoding.UTF8.GetByteCount(message.Start!) +
        (message.Payload is { } payload ? Encoding.UTF8.GetByteCount(payload) : 0L) + (message.ReplyTo is { } replyTo ? Encoding.UTF8.GetByteCount(replyTo) : 0);

    /// <summary>Refuses an event that one transaction cannot deliver to every workflow that waits for it.</summary>
    private static void RequireFits(List<StoredMessage> messages)
    {
        var sizes = messages.ConvertAll(ContentBytes);
        if (sizes.Any(size => size > EfStore.RootContentBytes) || sizes.Sum() > FoundationMetadataLimits.MessageContentBytes) throw FanoutFull();
    }

    /// <summary>
    /// Sends the messages in no particular order, because they bring the same event to different waits. Saves everything else that changed in
    /// <paramref name="engine"/> too.
    /// </summary>
    internal static async Task SendAsync(KernelDb db, ActorFoundationDbContext engine, IReadOnlyList<StoredMessage> messages, CancellationToken token)
    {
        db.InboxWrites.UnionWith(messages.Select(message => message.Partition));
        await EngineDialect.For(db).NumberAsync(engine, messages, token);
        engine.AddRange(messages);
        await engine.SaveChangesAsync(token);
    }

    private static RootAdmissionRefused FanoutFull() => new(Contract.RefusalReason.InboxFull, TimeSpan.FromSeconds(1));
}
