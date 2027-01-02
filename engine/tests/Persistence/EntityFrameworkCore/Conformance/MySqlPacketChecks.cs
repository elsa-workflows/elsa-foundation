using System.Text.Json;
using Elsa.Actors.Persistence.Conformance;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

internal static class MySqlPacketChecks
{
    internal static async Task RunAsync(EfProvider provider)
    {
        await CheckActorBatchAsync(provider);
        await CheckPlaybackAsync(provider);
    }

    private static async Task CheckActorBatchAsync(EfProvider provider)
    {
        await using var database = await provider.CreateAsync(2, new(Counting: true));
        var counter = database.Counter!;
        var context = new Context(database);
        var lease = await context.Take(0, lease: TimeSpan.FromMinutes(2));
        var outside = database.NewClient();

        // Connector/NET escapes the backslashes again. Each value fits on its own, but together they exceed 64 MiB.
        var state = "\"" + new string('\\', 7 * 1024 * 1024 - 2) + "\"";
        var rows = Enumerable.Range(0, 5).Select(index => Make.Row($"0/actor{index}", 1, state)).ToArray();
        var ids = rows.Select(row => row.Id).ToArray();
        var payload = new string('x', 1024 * 1024);
        var messages = rows.Select(row => Make.M(row.Id + "#1.0000", 1, payload: payload)).ToArray();
        var turns = rows.Select((row, index) => Make.Turn(row.Id, row, sent: [messages[index]])).ToArray();

        counter.Reset();
        var result = await context.Commit(0, lease.Epoch, 0, turns);
        var large = counter.Read();
        Context.That(result.Landed && result.Now > 0 && large.Commits == 1, $"missing atomic commit or fence time. {large.Detail}");
        var polled = (await outside.PollAsync(1, 1, TimeSpan.Zero, 10)).Messages;
        Context.That(polled.Select(item => item.Message).SequenceEqual(messages), "messages changed or out of order");
        Context.That(polled.Select(item => item.Seq).SequenceEqual(result.Seqs), "returned sequences differ from stored messages");

        // Refuse the last update after earlier packets have already executed in the transaction.
        var updates = rows.Select(row => Make.Turn(row.Id, row with { Revision = 2, State = state + " " }, expected: 1)).ToArray();
        updates[^1] = Make.Turn("0/missing", Make.Row("0/missing", 2, state), expected: 1);
        var refused = await context.Commit(0, lease.Epoch, rows.Length, updates);
        Context.That(!refused.Landed, "a missing update landed");
        await context.IsAt(0, lease.Epoch, rows.Length, "after the refused update");
        var stored = await outside.LoadAsync(ids);
        Context.That(stored.OrderBy(row => row.Id, StringComparer.Ordinal).SequenceEqual(rows), "a partial update survived");
        var journal = await outside.ReadJournalAsync(0, 0, 10);
        Context.That(journal.Select(entry => entry.Instance).SequenceEqual(ids), "wrong journal after rollback");

        // Each of the five values fits on its own. Together the larger ones need exactly two commands.
        var small = await UpdateAsync(1, "{}");
        var grouped = await UpdateAsync(2, "\"" + new string('x', 160 * 1024) + "\"");
        Context.That(grouped.RoundTrips == small.RoundTrips + 1,
            $"expected one extra command for the larger batch. Small {small.Detail}, larger {grouped.Detail}");

        async Task<CostReading> UpdateAsync(long revision, string value)
        {
            var batch = ids.Select(id => Make.Turn(id, Make.Row(id, revision + 1, value), expected: revision)).ToArray();
            counter.Reset();
            var update = await context.Commit(0, lease.Epoch, revision * rows.Length, batch);
            var cost = counter.Read();
            Context.That(update.Landed && cost.Commits == 1, $"expected one transaction at revision {revision}. {cost.Detail}");
            return cost;
        }
    }

    private static async Task CheckPlaybackAsync(EfProvider provider)
    {
        await using var database = await provider.CreateAsync(2, new(Counting: true));
        await using var admin = database.CreateContext();
        await using var inspect = admin.Open();
        var counter = database.Counter!;
        var context = new Context(database);
        var lease = await context.Take(0, lease: TimeSpan.FromMinutes(2));
        var outside = database.NewClient();

        const int count = 1024;
        const string id = "0/large";
        var initial = Make.Row(id, 1);
        var small = await AppendAsync(0, Entry(0, "root"));
        // The journal fits in one packet. Repeating the escaped observations in the same command exceeds 64 MiB.
        var node = new string('\\', 6 * 1024);
        // The existing root and invalid entries take slots but no new ordinals. Only the first invalid slot marks a gap.
        const string invalid = """{"NativeStructure":0}""";
        var outcomes = Enumerable.Range(0, count).Select(index => Entry(index, node));
        var entries = $"[{invalid},{string.Join(',', outcomes)},{invalid}]";
        var gaps = inspect.Set<PlaybackGapEntity>().AsNoTracking().Where(row => row.Actor == id);
        var activities = inspect.Set<PlaybackActivityEntity>().AsNoTracking().Where(row => row.Actor == id);
        var scopes = inspect.Set<PlaybackScopeEntity>().AsNoTracking().Where(row => row.Actor == id);

        // A late scope conflict must undo every activity batch, the journal, actor and position writes.
        var conflict = new PlaybackScopeEntity { Partition = 0, Actor = id, Scope = "frame0", Sequence = 4, Ordinal = 1 };
        inspect.Add(conflict);
        await inspect.SaveChangesAsync();
        try
        {
            await AppendAsync(1, entries);
            throw new InvalidOperationException("The conflicting scope was accepted.");
        }
        catch (StoreException exception) when (exception.Failure == Failure.Definite) { }

        await context.IsAt(0, lease.Epoch, 1, "after the scope conflict");
        Context.That((await outside.LoadAsync([id])).Single() == initial && !(await outside.ReadJournalAsync(0, 1, 1)).Any(),
            "a rejected playback write changed the actor or journal");
        Context.That(await activities.CountAsync() == 1 && await scopes.CountAsync() == 1 && !await gaps.AnyAsync(),
            "partial playback rows survived");
        inspect.Remove(conflict);
        await inspect.SaveChangesAsync();

        var large = await AppendAsync(1, entries);
        // Beyond the actor command, one journal, one activity batch, one scope and one gap would add four.
        // Require multiple activity batches even when the server could accept every activity in one packet.
        Context.That(large.RoundTrips > small.RoundTrips + 4,
            $"expected at least two activity batches. Small {small.Detail}, large {large.Detail}");
        await context.IsAt(0, lease.Epoch, 2, "after writing the large journal");
        Context.That((await outside.LoadAsync([id])).Single() == (initial with { Revision = 2 }),
            "playback committed without the actor update");
        Context.That((await outside.ReadJournalAsync(0, 1, 1)).Single().Entries == entries, "journal entries changed");
        Context.That((await gaps.SingleAsync()).Sequence == 2, "wrong playback gap");
        var observations = await activities.OrderBy(row => row.Sequence).ToArrayAsync();
        var members = await scopes.OrderBy(row => row.Sequence).ToArrayAsync();
        Context.That(observations.Length == count && members.Length == count - 1, "incomplete playback");
        Context.That(observations[0] is { Ordinal: 0, Sequence: 1 } && observations[0].Observation == Entry(0, "root"),
            "the existing root was replaced");
        for (var index = 1; index < count; index++)
        {
            var row = observations[index];
            Context.That(row.Ordinal == index && row.CommitOrdinal == index + 1 && row.Sequence == index + 3 &&
                row.Activity == $"frame{index}" && row.Observation == Entry(index, node), "wrong playback observation");
            var member = members[index - 1];
            Context.That(member.Scope == "frame0" && member.Sequence == row.Sequence && member.Ordinal == index, "wrong playback scope");
        }

        static string Entry(int index, string node) => JsonSerializer.Serialize(new
        {
            NativeStructure = 1, Kind = 2, At = 1, Frame = $"frame{index}", Node = node, Parent = index == 0 ? null : "frame0"
        });

        async Task<CostReading> AppendAsync(long position, string journal)
        {
            var turn = Make.Turn(id, initial with { Revision = position + 1 }, expected: position == 0 ? null : position, journal: journal);
            counter.Reset();
            var result = await context.Commit(0, lease.Epoch, position, [turn]);
            var cost = counter.Read();
            Context.That(result.Landed && cost.Commits == 1, $"expected one transaction at {position}. {cost.Detail}");
            return cost;
        }
    }
}
