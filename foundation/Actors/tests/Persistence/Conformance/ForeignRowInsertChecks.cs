namespace Elsa.Actors.Persistence.Conformance;

internal static class ForeignRowInsertChecks
{
    internal static readonly Case Case = new("batch integrity: a turn cannot insert the row of another id, however alike the two are spelled", Level.Required, Run);

    private static async Task Run(Context c)
    {
        var lease = await c.Take(0);
        var serial = 0;
        foreach (var (name, spelling) in new[] { ("Invoice", "invoice"), ("café", "CAFÉ"), ("space", "space "), ("A", "B") })
        {
            var prefix = "0/insert-" + ++serial + "/";
            var id = prefix + name; var other = prefix + spelling; var unrelated = prefix + "other";
            var before = await c.S.ReadJournalAsync(0, 0, 100);
            var messages = (await c.All(0)).Count;
            var sent = new Message("foreign-insert-" + serial, new("0/target"), "signal");
            await c.Refused(() => c.Commit(0, lease.Epoch, lease.Position, [Make.New(unrelated), Make.Turn(other, Make.Row(id, 1), sent: [sent])]));
            Context.That((await c.S.LoadAsync([id, other, unrelated])).Count == 0, "the refused batch left a row");
            Context.That(before.SequenceEqual(await c.S.ReadJournalAsync(0, 0, 100)) && messages == (await c.All(0)).Count,
                "the refused batch left history or a message");
        }
    }
}
