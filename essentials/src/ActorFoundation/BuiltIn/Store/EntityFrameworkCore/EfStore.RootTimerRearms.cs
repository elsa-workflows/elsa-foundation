using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.RootSelfStatements;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    // A recipe rejected by an ordinary Done timer is an authored plan refusal, rather than a lost commit.
    // This read makes that decision before the owner queues the command. The transactional bind repeats it.
    private async ValueTask<bool> CheckRootTimerRearmsAsync(string actor, int partition, IReadOnlyList<ParkTimerRecipe> recipes,
        CancellationToken token)
    {
        if (RootSelfIssuer is not { RearmsTimers: true } issuer || RootTimerMessages(actor, issuer, recipes) is not { } messages)
            return false;
        await using var db = create();
        await using var pinned = await BeginPinnedRootOperationAsync(db, token);
        return db.UsesRootTimerRearm &&
            await MatchPriorRootTimersAsync(db, actor, partition, issuer, messages, lockRows: false, token) is not null;
    }

    private static Dictionary<string, Message>? RootTimerMessages(string actor, FoundationSelfIssuer issuer,
        IReadOnlyList<ParkTimerRecipe> recipes)
    {
        if (recipes.Count is 0 or > InMemoryStore.MaxRestoreWaits ||
            recipes.Sum(FoundationRootParkTimer.RearmBytes) > InMemoryStore.MaxRestoreBytes) return null;
        var origin = CreationProtocol.Origin(actor, 1);
        var messages = new Dictionary<string, Message>(StringComparer.Ordinal);
        foreach (var recipe in recipes)
        {
            if (recipe.Id is not { } id || recipe.Kind is null || !FoundationSelfSend.HasTimerTag(issuer.Handle, origin, id)) return null;
            var timer = FoundationSelfSend.Create(actor, 1, id, recipe.Kind, recipe.Payload, recipe.Due);
            if (!FoundationSelfSend.IsSelfInput(timer, actor, 1) || !FoundationMetadataLimits.FitsComposed(timer) ||
                !messages.TryAdd(timer.InboxKey.Id, timer)) return null;
        }
        return messages;
    }

    private static async Task<PriorTimer[]?> MatchPriorRootTimersAsync(KernelDb db, string actor, int partition,
        FoundationSelfIssuer issuer, Dictionary<string, Message> messages, bool lockRows, CancellationToken token)
    {
        var prior = await ReadDoneRootTimersAsync(db, actor, partition, messages.Keys.ToArray(), lockRows, token);
        if (!prior[0].Fits) return null;
        var done = prior.Where(row => row.Id is not null).ToArray();
        foreach (var previous in done)
        {
            var recipe = messages[previous.Id!];
            if (previous.Kind != RootSelfTimerWire || previous.Sender != actor || previous.Due != recipe.Due ||
                previous.Start is not null || previous.KeepUntil is not null || previous.ReplyTo is not null || previous.JobGeneration != 0)
                return null;
            // A completed private timer can have no retained payload. An extant body must be the same recipe.
            if (previous.Payload is null) continue;
            try
            {
                if (DecodeRootSelf(new()
                    {
                        Id = previous.Id!, InboxScope = RootSelfScope, Target = actor, Kind = previous.Kind, Sender = previous.Sender,
                        Due = previous.Due!.Value, Payload = previous.Payload
                    }, issuer) != recipe) return null;
            }
            catch (Exception error) when (error is NotSupportedException or FormatException or System.Text.Json.JsonException)
            {
                return null;
            }
        }
        return done;
    }

    internal static async Task<bool> BindRootTimerRearmsAsync(KernelDb db, WorkerRoot root, long revision, FoundationSelfIssuer? issuer,
        IReadOnlyList<ParkTimerRecipe> recipes, string? restorableTimers, CancellationToken token)
    {
        if (recipes.Count == 0) return true;
        if (!db.UsesRootTimerRearm || issuer is not { RearmsTimers: true } || restorableTimers is null ||
            RootTimerMessages(root.Actor, issuer, recipes) is not { } messages)
            return false;
        var available = DurableKeyJson.Read<FoundationRootParkTimer[]>(restorableTimers)
            .Select(timer => timer.Id).ToHashSet(StringComparer.Ordinal);
        if (recipes.Any(recipe => available.Contains(recipe.Id))) return false;

        var done = await MatchPriorRootTimersAsync(db, root.Actor, root.Partition, issuer, messages, lockRows: true, token);
        if (done is null) return false;
        var statements = RootSelfStatements.For(db);
        var origin = CreationProtocol.Origin(root.Actor, 1);
        var ids = recipes.Select(recipe => origin + "#" + recipe.Id).ToArray();
        if (done.Length != 0)
        {
            var matched = done.Select(row => row.Id!).ToArray();
            var count = await statements.DeleteDoneTimersAsync(db, root.Actor, root.Partition, matched, token);
            if (count != done.Length) return false;
        }

        var wires = ids.Select(id => messages[id]).Select(message => EncodeRootSelfEnvelope(issuer, message,
            new(revision, 0, message.Kind, message.Due, Rearmed: true))).ToArray();
        // Include the removed sequence in the floor, even when deletion removed the former high-water row.
        var priorSequence = done.Length == 0 ? 0 : done.Max(row => row.Seq!.Value);
        return await statements.InsertRearmsAsync(db, root.Actor, root.Partition, ids, wires, priorSequence, token) == wires.Length;
    }

    private static Task<List<PriorTimer>> ReadDoneRootTimersAsync(KernelDb db, string actor, int partition, string[] ids,
        bool lockRows, CancellationToken token)
        => RootSelfStatements.For(db).ReadDoneTimersAsync(db, actor, partition, ids, lockRows, token);
}
