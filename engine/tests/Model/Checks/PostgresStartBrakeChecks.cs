using Elsa.Workflows.Engine.TestSupport;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.PostgreSql;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>
/// The start brake of two hosts on one PostgreSQL store. No owner runs: the check takes the hosts' partitions and beats for them, so that
/// every start that they accept stays waiting.
/// </summary>
internal static class PostgresStartBrakeChecks
{
    private const int Partitions = 8;
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(1);

    private sealed record Host(string Node, RootAdmissionPressure Pressure, EfStore Store, Contract.IIngress Ingress, PostgresDirectRequests Requests)
    {
        internal StartBrake Brake => Pressure.Brake;
        internal ValueTask<NodeBeat> BeatAsync(CancellationToken token) => Store.NodeHeartbeatAsync(Node, Lease, Lease, token);
    }

    internal static async Task<int> RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = deadline.Token;
        var actor = new RootAdmissionPressureChecks.PressureActor();
        var options = new DbContextOptionsBuilder<EngineDb>().UseNpgsql(
            Environment.GetEnvironmentVariable("ENGINE_PREVIEW_POSTGRES") ??
            throw new InvalidOperationException("Use an empty dedicated PostgreSQL database.")).Options;
        EngineDb Open() => PostgresPreviewHosting.CreateShippedContext(options, actor.Type);
        await using var db = Open();
        Check(await PostgresFixtureDatabase.IsEmptyAsync(db, token), "the PostgreSQL fixture is empty");
        await ProductStore.PrepareAsync(Open, token, Partitions);

        var tenant = ContractScopes.Bind("start-brake");
        var start = new Contract.Target.Start(new(actor.Type, TypeData: "serve"));
        var offered = 0;
        var clock = new RootAdmissionPressureChecks.RateClock();    // the hosts' clock, which stands still: the brake also judges by time
        var near = await OpenAsync("near");
        var far = await OpenAsync("far");
        int[] nearOwned = [0, 1, 2, 3], farOwned = [4, 5, 6, 7];
        var nearLease = await near.Store.TakeAsync(nearOwned, near.Node, Lease, token);
        await far.Store.TakeAsync(farOwned, far.Node, Lease, token);
        await near.BeatAsync(token);
        await far.BeatAsync(token);
        Check(await LagAsync(near.Node) == 0 && near.Brake.ToPublish(near.Node) is null, "an owner's first heartbeat stores that its host keeps up");

        var (taken, refused) = await OfferAsync(near, 300);
        Check(taken == 300 && !near.Brake.IsBehind, "a host that has not measured its pace takes every start at first");
        var nearStarts = await StartsAsync(nearOwned);
        var farStarts = await StartsAsync(farOwned);
        if (nearStarts < 80) throw new InvalidOperationException($"Only {nearStarts} of 300 starts went to four of eight partitions.");

        clock.Advance(TimeSpan.FromSeconds(5));
        await near.BeatAsync(token);
        (taken, refused) = await OfferAsync(near, 40);
        Check(taken > 0 && refused > 0 && await StartsAsync(nearOwned) == nearStarts && await StartsAsync(farOwned) == farStarts + taken,
            "once its owner has not ended a pass for 5 seconds, it refuses a start for its own owners as NodeBusy and takes one for another host's");
        farStarts += taken;
        near.Brake.Worked(near.Node, TimeSpan.FromSeconds(1), 1);     // the owner ends a pass in which it began one start in a second
        Check(near.Brake.IsBehind && near.Brake.ToPublish(near.Node) == (nearStarts - 1) * 1_000,
            "the starts that a host stored for its own owners wait for it, before any heartbeat");

        // Four of the messages are no starts that wait: one has begun, one was lost with an owner, one is not due, and one is another message.
        var others = await db.Messages.Where(row => nearOwned.Contains(row.Partition)).OrderBy(row => row.Id).Select(row => row.Id).Take(4).ToListAsync(token);
        await db.Messages.Where(row => row.Id == others[0]).ExecuteUpdateAsync(set => set.SetProperty(row => row.Done, true), token);
        await db.Messages.Where(row => row.Id == others[1]).ExecuteUpdateAsync(set => set.SetProperty(row => row.Attempts, 1), token);
        await db.Messages.Where(row => row.Id == others[2]).ExecuteUpdateAsync(set => set.SetProperty(row => row.Due, long.MaxValue / 2), token);
        await db.Messages.Where(row => row.Id == others[3]).ExecuteUpdateAsync(set => set.SetProperty(row => row.Kind, "input"), token);
        await near.BeatAsync(token);
        await near.BeatAsync(token);
        Check(await LagAsync(near.Node) == (nearStarts - 4) * 1_000,
            "the heartbeat counts the starts in its owner's partitions that are due, not done and not tried before, and stores how long one would wait");

        await far.BeatAsync(token);
        Check(far.Brake.IsBehindAt(0) && !far.Brake.IsBehindAt(4) && !far.Brake.IsBehind && !far.Brake.IsBehindEverywhere,
            "another host learns at its heartbeat which partitions belong to a host that is behind");
        (taken, refused) = await OfferAsync(far, 40);
        Check(taken > 0 && refused > 0 && await StartsAsync(nearOwned) == nearStarts && await StartsAsync(farOwned) == farStarts + taken,
            "it refuses a start for those partitions and takes one for its own");
        var edge = await EfStore.OpenStandalonePostgresPressureAsync(Open, token);
        Check(edge.Brake.IsBehindAt(0) && !edge.Brake.IsBehindAt(4), "a host that only receives requests learns it when it reads the store");

        // A host for which no partition is open. It protects the executable of a start first, as a product does.
        var reachable = true;
        EngineDb Reach() => reachable ? Open() : throw new InvalidOperationException("A start that is refused on arrival asks the database for nothing.");
        var closed = await OpenAsync("closed", Allow, Reach);
        closed.Brake.Elsewhere(Enumerable.Range(0, Partitions).ToHashSet(), Partitions);
        var due = await PostgresPreviewHosting.BindPreparedRootStartQualification(Reach, closed.Requests, tenant).StartAsync("closed-due", start.Spec, Allow, token);
        Check(due.Outcome == Contract.AdmissionOutcome.Accepted, "a start that a timer, a schedule or an event of a standalone trigger is due for is taken while no partition is open");
        reachable = false;
        var held = await closed.Ingress.RequestAsync(tenant, start, "closed-held", Contract.Kinds.Start, null, null,
            new(null, DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds()), token);
        Check(Braked(await closed.Ingress.SendAsync(tenant, start, "closed-one-way", Contract.Kinds.Start, cancellationToken: token)) &&
            Braked(await closed.Requests.BindProtectedRootStarts(tenant).StartAsync("closed-published", start.Spec, token)) &&
            held is { RefusalReason: Contract.RefusalReason.NodeBusy, RetryAfter: { } retry, Actor: null } && retry == TimeSpan.FromSeconds(1),
            "a start from outside is refused there without a call to the database: one-way, of a published workflow, and with a caller who waits for the answer");
        farStarts = await StartsAsync(farOwned);
        nearStarts = await StartsAsync(nearOwned);

        var moved = nearLease.Taken[0];
        await near.Store.ReleaseAsync(moved.Partition, moved.Epoch, token);
        await far.Store.TakeAsync([moved.Partition], far.Node, Lease, token);
        await far.BeatAsync(token);
        Check(!far.Brake.IsBehindAt(moved.Partition) && far.Brake.IsBehindAt(1), "a partition is open again once a host that keeps up has taken it over");

        await db.Messages.ExecuteUpdateAsync(set => set.SetProperty(row => row.Done, true), token);
        await near.BeatAsync(token);
        Check(!near.Brake.IsBehind && !near.Brake.IsBehindAt(1) && await LagAsync(near.Node) > 0,
            "a host has caught up when its heartbeat finds few starts waiting, whatever the store still holds for it");
        await near.BeatAsync(token);
        await far.BeatAsync(token);
        Check(await LagAsync(near.Node) == 0 && !far.Brake.IsBehindAt(1), "it says so at its next heartbeat, and the other hosts open its partitions at theirs");
        (taken, refused) = await OfferAsync(near, 20);
        Check(taken == 20, "and it takes every start again");

        await db.Nodes.Where(row => row.Id == near.Node).ExecuteUpdateAsync(set => set.SetProperty(row => row.LagMs, 7_000), token);
        var restarted = new EfStore(Open, postgres: true) { AdmissionPressure = RootAdmissionPressure.CreateDefault() };
        await restarted.NodeHeartbeatAsync(near.Node, Lease, Lease, token);
        Check(await LagAsync(near.Node) == 0, "a new process under an owner's name clears what the old one left in the store");
        return 0;

        async Task<Host> OpenAsync(string node, ProtectRootStartAsync? protect = null, Func<EngineDb>? open = null)
        {
            open ??= Open;
            var pressure = RootAdmissionPressure.CreateDefault(timeProvider: clock);
            var requests = PostgresPreviewHosting.CreateRequests(open, node, actor.Type, deduplicationWindow: null, pressure, protect);
            var ingress = await PostgresPreviewHosting.OpenFoundationAsync(open, actor.Type, requests, cancellationToken: token);
            return new(node, pressure, new EfStore(open, postgres: true) { AdmissionPressure = pressure }, ingress, requests);
        }

        // Offers new starts to a host, and tells how many it took and how many its brake refused.
        async Task<(int Taken, int Refused)> OfferAsync(Host host, int starts)
        {
            var (accepted, braked) = (0, 0);
            for (var index = 0; index < starts; index++)
            {
                var admission = await host.Ingress.SendAsync(tenant, start, "start-" + offered++, Contract.Kinds.Start, cancellationToken: token);
                if (admission.Outcome == Contract.AdmissionOutcome.Accepted) accepted++;
                else if (Braked(admission)) braked++;
                else throw new InvalidOperationException($"Expected a start to be accepted or refused by the brake, got {admission}.");
            }
            return (accepted, braked);
        }

        async Task<int> StartsAsync(int[] partitions)
        {
            await using var read = Open();
            return await read.Messages.CountAsync(row => partitions.Contains(row.Partition), token);
        }

        async Task<int> LagAsync(string node)
        {
            await using var read = Open();
            return await read.Nodes.Where(row => row.Id == node).Select(row => row.LagMs).SingleAsync(token);
        }
    }

    private static bool Braked(Contract.Admission admission) =>
        admission is { Outcome: Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.NodeBusy, RetryAfter: { } retry } && retry == TimeSpan.FromSeconds(1);

    private static ValueTask<bool> Allow(PendingRootStart start, CancellationToken token) => ValueTask.FromResult(true);

    private static void Check(bool pass, string description)
    {
        if (!pass) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }
}
