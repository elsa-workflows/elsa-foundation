using System.Collections.Concurrent;
using Elsa.Actors.Durable;
using Elsa.Actors.Nodes;
using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Workflows.Engine.Testing;
using Microsoft.EntityFrameworkCore;
using ActorCore = Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>
/// A group of partitions that is added to a database in use. Owners that serve the group take it, and an owner that runs since before
/// the group existed finishes its work when they are gone.
/// </summary>
internal static class ServerPartitionGroupChecks
{
    private const int Ordinary = 8, Group = 64;
    private const string Parent = "parent", BatchParent = "batch-parent";

    internal static async Task<int> RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var token = deadline.Token;
        var actor = new FamilyActor();
        var options = new DbContextOptionsBuilder<EngineDb>().UseServer(ServerDatabase.Connection).Options;
        EngineDb Open() => ServerHosting.CreateContext(options, actor.Type);
        await using var db = Open();
        Check(await ServerDatabase.IsEmptyAsync(db, token), "the check has an empty database");
        await ProductStore.PrepareAsync(Open, token, Ordinary);
        // This host starts workflows and runs none.
        var usesGroup = true;
        var pressure = RootAdmissionPressure.CreateDefault(selectGroup: (_, start) => usesGroup && start.Definition == BatchParent ? 1 : 0,
            groups: [new(1, "batch", Owners: 1)]);
        var ingress = await ServerHosting.OpenFoundationAsync(Open, actor.Type,
            ServerHosting.CreateRequests(Open, "edge", actor.Type, deduplicationWindow: null, pressure), cancellationToken: token);
        var tenant = ContractScopes.Bind("partition-groups");
        var started = 0;

        await using var early = await StartOwnerAsync("early");
        await StartAsync(20, Parent);
        await WaitAsync("the owner finishes the workflows of a database without groups", AllEndedAsync);

        db.Partitions.Add(new PartitionEntity { Id = Ordinary });
        await db.SaveChangesAsync(token);
        await RefusesAsync("a database with a part of a group is refused");
        await db.Partitions.Where(row => row.Id == Ordinary).ExecuteDeleteAsync(token);
        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => ProductStore.PrepareAsync(Open, token, Ordinary, groups: 1)));
        await ProductStore.PrepareAsync(Open, token, Ordinary);
        Check(await db.Partitions.CountAsync(token) == Ordinary + Group, "hosts that add the group at the same time add it once, and a host without it leaves it there");

        var batch = await StartOwnerAsync("batch-group-1");
        await WaitAsync("an owner of the group takes the whole group and nothing else", () => HoldsAsync(early.Node, batch.Node));
        await StartBothAsync();
        await WaitAsync("workflows with a child and background jobs finish in either kind of partition", AllEndedAsync);
        Check(await HoldsAsync(early.Node, batch.Node), "each owner kept its own partitions meanwhile");

        await batch.KillAsync();
        await StartBothAsync();
        await WaitAsync("the owner from before the group finishes the group's work after the last owner of the group died", AllEndedAsync);
        Check(await HoldsAsync(early.Node, early.Node), "it holds the group then");

        await using var later = await StartOwnerAsync("later-group-1");
        await StartBothAsync();
        await WaitAsync("it gives the group back to the next owner of the group", () => HoldsAsync(early.Node, later.Node));
        await WaitAsync("the workflows that started meanwhile finish", AllEndedAsync);

        await later.StopAsync(token);
        await using var restarted = await StartOwnerAsync("restarted");
        await StartBothAsync();
        await WaitAsync("hosts that no longer know the group finish what is left in it", AllEndedAsync);

        var first = await SendAsync("repeated", BatchParent);
        usesGroup = false;
        var again = await SendAsync("repeated", BatchParent);
        Check(first.Outcome == ActorCore.AdmissionOutcome.Accepted && again.Outcome == ActorCore.AdmissionOutcome.Duplicate && again.Actor == first.Actor,
            "a start that is repeated after the host changed its rule is the start from before");
        Check(early.Errors + later.Errors + restarted.Errors == 0, "no owner reported an error");
        return 0;

        async Task<RuntimeNode> StartOwnerAsync(string node) => await ServerHosting.StartAsync(Open, node, actor,
            cause => throw new InvalidOperationException(cause), options: null, token, onFault: null, ServerHosting.CreateRequests(Open, node, actor.Type),
            jobWorkers: RoutedJob.For(tenant.Tenant, actor));

        async Task StartBothAsync()
        {
            await StartAsync(20, Parent);
            await StartAsync(20, BatchParent);
        }

        async Task StartAsync(int starts, string parent)
        {
            for (var index = 0; index < starts; index++)
            {
                var admission = await SendAsync("start-" + started++, parent);
                if (admission.Outcome != ActorCore.AdmissionOutcome.Accepted) throw new InvalidOperationException($"Expected a start to be accepted, got {admission}.");
            }
        }

        ValueTask<ActorCore.Admission> SendAsync(string key, string parent) =>
            ingress.SendAsync(tenant, new ActorCore.Target.Start(new(actor.Type, TypeData: parent)), key, ActorCore.Kinds.Start, cancellationToken: token);

        Task<bool> AllEndedAsync() => Task.FromResult(actor.Ended.Count == started);

        async Task<bool> HoldsAsync(string ordinary, string group) =>
            !await db.Partitions.AnyAsync(row => row.Owner == null || row.Owner != (row.Id < Ordinary ? ordinary : group), token);

        async Task RefusesAsync(string expectation)
        {
            try { await ProductStore.PrepareAsync(Open, token, Ordinary); }
            catch (StoreFormatException) { Check(true, expectation); return; }
            Check(false, expectation);
        }

        async Task WaitAsync(string expectation, Func<Task<bool>> reached)
        {
            try { while (!await reached()) await Task.Delay(100, token); }
            catch (OperationCanceledException) { throw new TimeoutException("In time: " + expectation); }
            Check(true, expectation);
        }
    }

    private static void Check(bool result, string expectation)
    {
        if (!result) throw new InvalidOperationException(expectation);
        Console.WriteLine("ok " + expectation);
    }

    /// <summary>A parent starts a child in its own partition and waits for it. Both run one background job and end with its result.</summary>
    private sealed class FamilyActor : ActorCore.IActorType
    {
        /// <summary>The parents that ended.</summary>
        internal ConcurrentDictionary<ActorCore.ActorRef, bool> Ended { get; } = [];
        public string Type => "family";
        public bool Withholds(ActorCore.ActorHeader header) => false;
        public bool ProtectsDeletion(ActorCore.ActorHeader header, string state, long now) => false;
        public long TerminalGrowth(ActorCore.ActorHeader header, string state) => 0;
        public ActorCore.RestorePlan RestoreWaits(ActorCore.ActorHeader header, string state) => new([], [], []);
        public ValueTask<object?> ExecuteJobAsync(ActorCore.IJob job, CancellationToken token) => new(7);

        public ValueTask TurnAsync(ActorCore.IActorTurn turn, CancellationToken token)
        {
            foreach (var input in turn.Inbox)
                if (input.Kind == ActorCore.Kinds.Start && turn.Header.TypeData is Parent or BatchParent)
                {
                    turn.State = "waiting";
                    turn.Start(new(Type, TypeData: "child"));
                }
                else if (input.Kind is ActorCore.Kinds.Start or ActorCore.Kinds.ChildFinished)
                {
                    turn.State = "waiting";
                    turn.StartJob("work", timeout: TimeSpan.FromMinutes(1));
                }
                else if (input.Kind == ActorCore.Kinds.JobFinished)
                {
                    turn.End(ActorCore.ActorStatus.Finished);
                    if (turn.Header.TypeData is Parent or BatchParent) Ended.TryAdd(turn.Header.Ref, true);
                }
            return ValueTask.CompletedTask;
        }
    }
}
