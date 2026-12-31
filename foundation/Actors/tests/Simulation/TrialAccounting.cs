namespace Elsa.Actors.Simulation;

public static class TrialAccounting
{
    public static async Task CheckStoreTrialCount(bool landed)
    {
        var now = 1_700_000_000_000L;
        var lease = TimeSpan.FromMilliseconds(50);
        var store = new InMemoryStore(2, () => now);
        var owner = await store.TakeAsync(0, "first", lease) ?? throw new InvalidOperationException("first take was refused");
        var actor = InstanceRef.In(0, "accounting");
        var key = InboxKey.Ticket(actor.Id, "work");
        var message = new Message(key.Id, actor, Kinds.Job).WithInboxScope(key.Scope).AsEngineTicket();
        var send = new TurnCommit(actor.Id, null, null, [], [], [message], [], [], null);
        var begin = new CommitBatch(0, owner.Epoch, owner.Position, lease, false, [send], [], []);
        Require((await store.CommitAsync(begin)).Landed, "the real store did not commit the test ticket");
        var mark = begin with { Turns = [], Trial = [key] };
        Require((await store.CommitAsync(mark)).Landed, "the real store did not mark the trial");
        var clear = mark with { Trial = [], ClearJobTrials = [key] };
        if (landed)
        {
            Require((await store.CommitAsync(clear)).Landed, "the store did not clear the trial");
            var row = store.Messages[key];
            Require(row.Trial == 0 && row.Seen == owner.Epoch && row.Attempts == 0 && !row.Done && !row.Held,
                "the trial clear altered the other logical job fields");
            try
            {
                await store.CommitAsync(clear);
                throw new InvalidOperationException("a second clear landed without a current trial");
            }
            catch (StoreException error) when (error.Failure == Failure.Unknown) { }
        }

        now += 51;
        Require(await store.TakeAsync(0, "second", lease) is not null, "second take was refused");
        var charged = landed ? 0 : 1;
        Require(!(await store.CommitAsync(clear)).Landed && store.Messages[key].Attempts == charged,
            "the stale owner cleared a newer fence or its trial was mischarged");
        now += 51;
        Require(await store.TakeAsync(0, "third", lease) is not null && store.Messages[key].Attempts == charged,
            "the store charged one old trial to two takeovers");
    }

    private static void Require(bool result, string message)
    {
        if (!result) throw new InvalidOperationException(message);
    }
}
