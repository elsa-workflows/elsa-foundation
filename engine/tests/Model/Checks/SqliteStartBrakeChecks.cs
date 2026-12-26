using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Nodes;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Elsa.Workflows.Engine.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>The start brake of a host on a SQLite store: which starts it refuses, and that a running owner tells it of its work.</summary>
internal static class SqliteStartBrakeChecks
{
    private const string Node = "sqlite-brake";
    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Second = TimeSpan.FromSeconds(1);
    private static readonly Contract.BoundScope Tenant = ContractScopes.Bind("start-brake");

    internal static async Task<int> RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var folder = Directory.CreateTempSubdirectory("sqlite-start-brake-");
        try
        {
            await RoutesAsync(Path.Combine(folder.FullName, "routes.db"), deadline.Token);
            await OwnerAsync(Path.Combine(folder.FullName, "owner.db"), deadline.Token);
        }
        finally { folder.Delete(recursive: true); }
        return 0;
    }

    /// <summary>
    /// The host as a product composes it, behind. No owner runs: the check takes its partitions and beats for it, so that every
    /// start that it accepts stays waiting.
    /// </summary>
    private static async Task RoutesAsync(string path, CancellationToken token)
    {
        var actor = new Slow(TimeSpan.Zero);
        var foundation = SqliteEmbeddedFoundation.WithRootStartProtection(path, Node, actor.Type, Allow, RootAdmissionPressure.DefaultTenantRequestsPerSecond);
        await foundation.InstallAsync(token);
        EngineDb Open() => OpenDatabase(path);
        var pressure = foundation.EventStarts.Pressure ?? throw new InvalidOperationException("A SQLite host has an admission pressure.");
        var store = new EfStore(Open, postgres: false) { AdmissionPressure = pressure };
        int[] partitions;
        await using (var db = Open()) partitions = await db.Partitions.Select(row => row.Id).ToArrayAsync(token);
        await store.TakeAsync(partitions, Node, Lease, token);
        await store.NodeHeartbeatAsync(Node, Lease, Lease, token);

        var ingress = await foundation.OpenIngressAsync(token);
        var spec = new Contract.StartSpec(actor.Type, TypeData: "serve");
        var start = new Contract.Target.Start(spec);
        var taken = 0;
        for (var index = 0; index < 70; index++)
            if (await ingress.SendAsync(Tenant, start, "waiting-" + index, Contract.Kinds.Start, cancellationToken: token) is { Outcome: Contract.AdmissionOutcome.Accepted }) taken++;
        Check(taken == 70 && !pressure.Brake.IsBehind, "a host that has not measured its pace takes every start");
        pressure.Brake.Worked(Node, Second, 1);     // the owner ends a pass in which it began one start in a second
        Check(pressure.Brake.IsBehind, "a SQLite host is behind once a new start would wait too long for its owner");

        var held = await ingress.RequestAsync(Tenant, start, "held", Contract.Kinds.Start, null, null,
            new(null, DateTimeOffset.UtcNow.AddMinutes(1).ToUnixTimeMilliseconds()), token);
        Check(Braked(await ingress.SendAsync(Tenant, start, "one-way", Contract.Kinds.Start, cancellationToken: token)) &&
            Braked(await foundation.BindProtectedRootStarts(Tenant).StartAsync("published", spec, token)) &&
            held is { RefusalReason: Contract.RefusalReason.NodeBusy, RetryAfter: { } retry, Actor: null } && retry == Second,
            "it refuses a start from outside as NodeBusy: one-way, of a published workflow, and with a caller who waits for the answer");
        Check(await foundation.BindPreparedRootStartQualification(Tenant).StartAsync("due", spec, Allow, token) is { Outcome: Contract.AdmissionOutcome.Accepted },
            "it takes a start that a timer, a schedule or an event of a standalone trigger is due for");
        await store.NodeHeartbeatAsync(Node, Lease, Lease, token);
        Check(await LagAsync(Open, token) == 70_000, "its heartbeat stores how long a start would wait, the triggered one counted");
    }

    /// <summary>
    /// A running owner that begins ten starts a second at most. The brake's clock stands still, so the host is never behind because of
    /// an owner's silence: only the pace that the owner tells of can put the brake on.
    /// </summary>
    private static async Task OwnerAsync(string path, CancellationToken token)
    {
        var actor = new Slow(TimeSpan.FromMilliseconds(100));
        var eventHost = new RootPublicEventHost(actor.Type);
        EngineDb Open() => OpenDatabase(path, eventHost);
        await using (var db = Open()) await ProductStore.PrepareAsync(db, token);
        var pressure = RootAdmissionPressure.CreateDefault(timeProvider: new RootAdmissionPressureChecks.RateClock());
        var requests = SqliteEmbeddedHosting.CreateRequests(path, Node, actor.Type, pressure: pressure);
        var ingress = await SqliteEmbeddedHosting.OpenFoundationWithRequestsAsync(path, actor.Type, requests, token);
        var loops = new LoopOptions { HeartbeatEvery = TimeSpan.FromMilliseconds(150), PollInterval = TimeSpan.FromMilliseconds(30) };
        await using var owner = await SqliteEmbeddedHosting.StartFoundationAsync(path, Node, actor, cause => throw new InvalidOperationException(cause), loops,
            cancellationToken: token, requests: requests);
        var start = new Contract.Target.Start(new(actor.Type, TypeData: "serve"));
        var offered = 0;

        // Two seconds of work with starts waiting: enough for the owner to measure its pace.
        var (taken, refused) = await OfferAsync(20);
        Check(taken == 20, "a host that has not measured its pace takes every start");
        await UntilAsync(async () =>
        {
            await using var db = Open();
            return !await db.Messages.AnyAsync(row => !row.Done, token);
        });

        (taken, refused) = await OfferAsync(400);
        Check(refused > 0 && taken >= 64, $"a SQLite host that is given more starts than its owner begins refuses new ones (after {taken} of 400)");
        Check(await requests.BindProtectedRootStarts(Tenant, Allow, triggered: true).StartAsync("due", start.Spec, token) is { Outcome: Contract.AdmissionOutcome.Accepted },
            "and still takes a start that a timer, a schedule or an event is due for");
        await UntilAsync(async () => await LagAsync(Open, token) > 0);
        Console.WriteLine("ok its heartbeat stores how long a start would wait");

        await UntilAsync(() => Task.FromResult(!pressure.Brake.IsBehind));
        (taken, refused) = await OfferAsync(1);
        Check(taken == 1, "it takes starts again once its owner has caught up");
        await UntilAsync(async () => await LagAsync(Open, token) == 0);
        Console.WriteLine("ok and its heartbeat stores that");

        // Offers new starts, and tells how many the host took and how many its brake refused.
        async Task<(int Taken, int Refused)> OfferAsync(int starts)
        {
            var (accepted, braked) = (0, 0);
            for (var index = 0; index < starts; index++)
            {
                var admission = await ingress.SendAsync(Tenant, start, "start-" + offered++, Contract.Kinds.Start, cancellationToken: token);
                if (admission.Outcome == Contract.AdmissionOutcome.Accepted) accepted++;
                else if (Braked(admission)) braked++;
                else throw new InvalidOperationException($"Expected a start to be accepted or refused by the brake, got {admission}.");
            }
            return (accepted, braked);
        }

        async Task UntilAsync(Func<Task<bool>> condition)
        {
            while (!await condition()) await Task.Delay(25, token);
        }
    }

    private static bool Braked(Contract.Admission admission) =>
        admission is { Outcome: Contract.AdmissionOutcome.Refused, Reason: Contract.RefusalReason.NodeBusy, RetryAfter: { } retry } && retry == Second;

    private static EngineDb OpenDatabase(string path, RootPublicEventHost? eventHost = null) => EngineDb.ForRoots(new DbContextOptionsBuilder<EngineDb>()
        .UseSqlite(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false, DefaultTimeout = 8 }.ToString()).Options, publicEventHost: eventHost);

    private static async Task<int> LagAsync(Func<EngineDb> open, CancellationToken token)
    {
        await using var db = open();
        return await db.Nodes.Where(row => row.Id == Node).Select(row => row.LagMs).SingleAsync(token);
    }

    private static ValueTask<bool> Allow(PendingRootStart start, CancellationToken token) => ValueTask.FromResult(true);

    private static void Check(bool pass, string description)
    {
        if (!pass) throw new InvalidOperationException(description);
        Console.WriteLine("ok " + description);
    }

    /// <summary>A workflow whose first step takes <paramref name="step"/>.</summary>
    private sealed class Slow(TimeSpan step) : Contract.IActorType
    {
        public string Type => "start-brake-probe";
        public bool Withholds(Contract.ActorHeader header) => false;
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => throw new NotSupportedException();
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken token) => throw new NotSupportedException();

        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken token)
        {
            Thread.Sleep(step);     // on the owner's thread: one that waits here keeps the owner from its next step
            turn.State = "\"ready\"";
            return ValueTask.CompletedTask;
        }
    }
}
