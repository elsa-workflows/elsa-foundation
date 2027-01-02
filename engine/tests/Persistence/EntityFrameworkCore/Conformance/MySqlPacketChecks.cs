using Elsa.Actors.Persistence.Conformance;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

internal static class MySqlPacketChecks
{
    internal static async Task RunAsync(EfProvider provider)
    {
        await using var database = await provider.CreateAsync(2, new(Counting: true));
        var counter = database.Counter!;
        var context = new Context(database);
        var lease = await context.Take(0, lease: TimeSpan.FromMinutes(2));
        var outside = database.NewClient();

        // Connector/NET escapes the backslashes again. Each value fits at 17 MiB, but together they exceed 64 MiB.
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
}
