using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.PostgreSql;
using Elsa.Workflows.Engine.Nodes;
using Microsoft.EntityFrameworkCore;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class PostgresPreviewHostChecks
{
    internal static async Task<int> RunAsync()
    {
        // The watchdog waits more than eight leases before it asks to end the process.
        using var deadline = new CancellationTokenSource(Defaults.Lease * 15);
        var stop = deadline.Token;
        var connection = Environment.GetEnvironmentVariable("ENGINE_PREVIEW_POSTGRES")
            ?? throw new InvalidOperationException("Use a dedicated PostgreSQL fixture database.");
        var actor = new ProbeActor("external actor");
        foreach (var (name, type, timing, parameter) in new (string, ProbeActor, LoopOptions?, string)[]
        {
            ("bad\0id", actor, null, "node"),
            ("bad\ud800id", actor, null, "node"),
            ("preview", new(" "), null, "actorType"),
            ("preview", new("bad\ud800type"), null, "actorType"),
            ("preview", actor, new() { BalanceEvery = TimeSpan.Zero }, "options"),
            ("preview", actor, new() { PollInterval = TimeSpan.FromTicks(1) }, "options"),
            ("preview", actor, new() { Window = TimeSpan.Zero }, "options")
        })
        {
            try
            {
                await using var invalid = await PostgresPreviewHosting.StartAsync(
                    () => throw new InvalidOperationException("Invalid host configuration opened the database."),
                    name, type, Environment.FailFast, timing, stop);
                throw new InvalidOperationException("Invalid host configuration started a node.");
            }
            catch (ArgumentException error) when (error.ParamName == parameter)
            {
                Console.WriteLine($"ok invalid {parameter} refused before opening the database");
            }
        }

        var data = new DbContextOptionsBuilder<EngineDb>().UseNpgsql(connection).Options;
        EngineDb Open(DbContextOptions<EngineDb> options) => PostgresPreviewHosting.CreateShippedContext(options, actor.Type);
        await using (var db = Open(data))
        {
            if (!await PostgresFixtureDatabase.IsEmptyAsync(db, stop))
                throw new InvalidOperationException("The watchdog fixture requires an empty PostgreSQL database.");
            await ProductStore.PrepareAsync(db, stop);
        }
        var store = new EfStore(() => Open(data), postgres: true);
        var ingress = new PostgresRootIngress(new(() => Open(data), TimeSpan.FromHours(1)), actor.Type);
        var reads = await ProductStore.OpenReadsAsync(store, () => Open(data), stop);
        var scope = EmbeddedTenant.Bind("preview-host");
        var admitted = await ingress.SendAsync(scope, new Contract.Target.Start(new(actor.Type, "fixture")),
            "start-external", Contract.Kinds.Start, cancellationToken: stop);
        if (admitted is not { Outcome: Contract.AdmissionOutcome.Accepted, Actor: { } root })
            throw new InvalidOperationException("The public start must succeed before launching the host.");

        using var unblocked = new ManualResetEventSlim(initialState: true);
        var escalated = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new InvalidOperationException("Fixture escalation failed.");
        // The store opens its context before its first await, so blocking here keeps the thread of its caller.
        EngineDb OpenUnlessBlocked()
        {
            unblocked.Wait();
            return Open(data);
        }
        await using var service = new PostgresPreviewHostedService(OpenUnlessBlocked, "preview-host",
            actor, _ =>
            {
                escalated.TrySetResult();
                throw failure;
            }, new() { PollInterval = TimeSpan.FromMilliseconds(25) },
            requests: PostgresPreviewHosting.CreateRequests(OpenUnlessBlocked, "preview-host", actor.Type));
        if (service.LastError is not null)
            throw new InvalidOperationException("A node that has not started has no runtime error.");
        await service.StartAsync(stop);
        try
        {
            Contract.ActorView? view;
            while ((view = await reads.GetAsync(scope, root, stop)) is not { Header.Status: Contract.ActorStatus.Finished })
            {
                if (service.LastError is { } error) throw new InvalidOperationException("The host failed before serving the actor.", error);
                await Task.Delay(25, stop);
            }
            if (view.Header.Type != actor.Type || actor.Turns != 1 ||
                (await reads.TailAsync(scope, root, cancellationToken: stop)).Items.Count == 0)
                throw new InvalidOperationException("The launcher must serve the public actor and journal its one terminal turn.");
            Console.WriteLine("ok the terminal header names the actor type and the journal is nonempty");

            unblocked.Reset();
            await escalated.Task.WaitAsync(stop);
            Console.WriteLine("ok the host watchdog invokes the supplied escalation policy for a store call that blocks its caller");
            while (service.LastError is null) await Task.Delay(25, stop);
            if (service.LastError != failure)
                throw new InvalidOperationException("The hosted service must report the watchdog loop error.", service.LastError);
            Console.WriteLine("ok the hosted service reports the watchdog loop error");
        }
        finally
        {
            // This fixture records the process-termination policy and releases the blocked calls to leave normally.
            unblocked.Set();
        }
        await service.StopAsync(stop);
        return 0;
    }

    private sealed class ProbeActor(string type) : Contract.IActorType
    {
        public string Type => type;
        public int Turns => Volatile.Read(ref _turns);
        private int _turns;

        public bool Withholds(Contract.ActorHeader header) => false;
        public ValueTask TurnAsync(Contract.IActorTurn turn, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _turns);
            turn.End(Contract.ActorStatus.Finished);
            return ValueTask.CompletedTask;
        }
        public ValueTask<object?> ExecuteJobAsync(Contract.IJob job, CancellationToken cancellationToken) => throw new NotSupportedException();
        public Contract.RestorePlan RestoreWaits(Contract.ActorHeader header, string state) => throw new NotSupportedException();
        public long TerminalGrowth(Contract.ActorHeader header, string state) => 0;
        public bool ProtectsDeletion(Contract.ActorHeader header, string state, long now) => false;
    }
}
