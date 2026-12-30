using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Exercises the provider's format locks and the exact headers used in fenced writes.</summary>
public static class FormatFixture
{
    public static Task<IDbContextTransaction> BeginReadAsync(ActorDb db, CancellationToken token) =>
        EngineDialect.For(db).BeginHoldingFormatAsync(db, readOnly: true, token);

    public static Task HoldFormatAsync(ActorDb db, CancellationToken token) =>
        EngineDialect.For(db).HoldFormatAsync(db, token);

    public static ValueTask<(Polled Poll, IReadOnlyList<ActorLookup>? Lookups)> PollLookupsAsync(this StoreProbe store,
        IReadOnlyCollection<PartitionFence> fences, TimeSpan horizon, int limit, Func<Polled, string[]> selectLookups, CancellationToken token) =>
        ((IOwnerPollLookups)store.WorkerStore).PollLookupsAsync(fences, horizon, limit, selectLookups, token);

    public static Message DecodeCreator(MessageEntity row) => CreatorRows.Decode(row);
    public static string? DispatchReference(this InstanceRow row) => row.FoundationDispatchHeader?.Reference;
    public static long TerminalGrowth(this InstanceRow row) => row.FoundationDispatchHeader!.TerminalGrowth;

    public static TurnCommit Birth(string tenant, string reference, Message creator, string state)
    {
        var start = creator.Start!;
        var header = new FoundationHeaderChange(start.Definition, new Dictionary<string, string>());
        var row = new InstanceRow(creator.Target.Id, start.Model, start.Definition, InstanceStatus.Running, state, 1, null,
            History: start.History, StateVersion: 1, Creation: 1, StartIntent: CreationProtocol.Fingerprint(start, creator.Kind, creator.Payload))
        {
            NextJobGeneration = 0,
            FoundationDispatchHeader = new(tenant, reference, header)
        };
        return new TurnCommit(row.Id, row, null, [creator.InboxKey], [], [], [], [], "[]")
            { Header = header, Command = new StartActor(creator) };
    }

    /// <summary>The first turn as it is saved when it fails: the actor is parked and keeps the message that started it.</summary>
    public static TurnCommit FailedBirth(string tenant, string reference, Message creator)
    {
        var birth = Birth(tenant, reference, creator, "null");
        var row = birth.Row!.WithFoundationState(null) with { Status = InstanceStatus.Faulted, Fault = "failed" };
        return birth with
        {
            Row = row, Consumed = [], Done = birth.Consumed, Unsubscribe = true, OpensPark = true,
            Command = new ParkActor([creator]) { Opens = true, Reason = ParkKeepReason.Consumed }
        };
    }

    public static TurnCommit Relabel(InstanceRow current, string typeData, IReadOnlyDictionary<string, string> labels, Message input)
    {
        var change = new FoundationHeaderChange(typeData, labels);
        var relabelled = current with
        {
            Revision = current.Revision + 1,
            FoundationDispatchHeader = current.FoundationDispatchHeader! with { Header = change }
        };
        return TestTurns.Continue(new TurnCommit(current.Id, relabelled, current.Revision, [], [input.InboxKey], [], [], [], null) { Header = change }, input);
    }
}
