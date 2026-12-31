using System.Collections.Concurrent;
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
    private const string Parent = "parent";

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
        var ingress = await ServerHosting.OpenFoundationAsync(Open, actor.Type, cancellationToken: token);
        var tenant = ContractScopes.Bind("partition-groups");
        var started = 0;

        await using var early = await StartOwnerAsync("early");
        await StartAsync(20, Ordinary);
        await WaitAsync("the owner finishes the workflows of a database without groups", AllEndedAsync);

        db.Partitions.Add(new PartitionEntity { Id = Ordinary });
        await db.SaveChangesAsync(token);
        await RefusesAsync("a database with a part of a group is refused");
        db.Partitions.AddRange(Enumerable.Range(Ordinary + 1, Group - 1).Select(id => new PartitionEntity { Id = id }));
        await db.SaveChangesAsync(token);
        await ProductStore.PrepareAsync(Open, token, Ordinary);

        var batch = await StartOwnerAsync("batch-group-1");
        await WaitAsync("an owner of the group takes the whole group and nothing else", () => HoldsAsync(early.Node, batch.Node));
        await StartAsync(40, Ordinary + Group);
        await WaitAsync("workflows with a child and background jobs finish in either kind of partition", AllEndedAsync);
        Check(await HoldsAsync(early.Node, batch.Node), "each owner kept its own partitions meanwhile");

        await batch.KillAsync();
        await StartAsync(40, Ordinary + Group);
        await WaitAsync("the owner from before the group finishes the group's work after the last owner of the group died", AllEndedAsync);
        Check(await HoldsAsync(early.Node, early.Node), "it holds the group then");

        await using var later = await StartOwnerAsync("later-group-1");
        await StartAsync(40, Ordinary + Group);
        await WaitAsync("it gives the group back to the next owner of the group", () => HoldsAsync(early.Node, later.Node));
        await WaitAsync("the workflows that started meanwhile finish", AllEndedAsync);

        await later.StopAsync(token);
        await using var restarted = await StartOwnerAsync("restarted");
        await StartAsync(40, Ordinary + Group);
        await WaitAsync("hosts that no longer know the group finish what is left in it", AllEndedAsync);
        Check(early.Errors + later.Errors + restarted.Errors == 0, "no owner reported an error");
        return 0;

        async Task<RuntimeNode> StartOwnerAsync(string node) => await ServerHosting.StartAsync(Open, node, actor,
            cause => throw new InvalidOperationException(cause), options: null, token, onFault: null, ServerHosting.CreateRequests(Open, node, actor.Type),
            jobWorkers: RoutedJob.For(tenant.Tenant, actor));

        // The product places no start in a group yet. While the issuer counts the group's partitions too, it does.
        async Task StartAsync(int starts, int partitions)
        {
            await CountAsync(partitions);
            for (var index = 0; index < starts; index++)
            {
                var admission = await ingress.SendAsync(tenant, new ActorCore.Target.Start(new(actor.Type, TypeData: Parent)), "start-" + started++,
                    ActorCore.Kinds.Start, cancellationToken: token);
                if (admission.Outcome != ActorCore.AdmissionOutcome.Accepted) throw new InvalidOperationException($"Expected a start to be accepted, got {admission}.");
            }
            await CountAsync(Ordinary);
        }

        Task CountAsync(int partitions) => db.Database.ExecuteSqlAsync($"""UPDATE "elsa_engine_reference_issuer" SET "PartitionCount" = {partitions}""", token);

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
                if (input.Kind == ActorCore.Kinds.Start && turn.Header.TypeData == Parent)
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
                    if (turn.Header.TypeData == Parent) Ended.TryAdd(turn.Header.Ref, true);
                }
            return ValueTask.CompletedTask;
        }
    }
}
