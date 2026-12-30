using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Exercises the provider's format locks and the exact headers and creator witnesses used in fenced writes.</summary>
public static class FormatFixture
{
    public static Task<IDbContextTransaction> BeginReadAsync(ActorDb db, CancellationToken token) =>
        EngineDialect.For(db).BeginHoldingFormatAsync(db, readOnly: true, token);

    public static Task HoldFormatAsync(ActorDb db, CancellationToken token) =>
        EngineDialect.For(db).HoldFormatAsync(db, token);

    public static ValueTask<(Polled Poll, IReadOnlyList<ActorLookup>? Lookups)> PollLookupsAsync(this StoreProbe store,
        IReadOnlyCollection<PartitionFence> fences, TimeSpan horizon, int limit, Func<Polled, string[]> selectLookups, CancellationToken token) =>
        ((IOwnerPollLookups)store.WorkerStore).PollLookupsAsync(fences, horizon, limit, selectLookups, token);

    public static Message? WitnessEnvelope(this Stored admitted) => admitted.RootCreator?.Envelope;
    public static Message DecodeCreator(MessageEntity row) => CreatorRows.Decode(row);
    public static string? DispatchReference(this InstanceRow row) => row.FoundationDispatchHeader?.Reference;
    public static long TerminalGrowth(this InstanceRow row) => row.FoundationDispatchHeader!.TerminalGrowth;

    public static TurnCommit Birth(string tenant, string reference, Message creator, string state, Stored? admitted = null)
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
            { Header = header, RootCreator = admitted?.RootCreator, Command = new StartActor() };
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
