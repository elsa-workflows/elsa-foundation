using System.Data.Common;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.PostgreSql;
using Elsa.Workflows.Engine.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model.Checks;

internal static class PostgresPreviewHostChecks
{
    internal static async Task<int> RunAsync()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var stop = deadline.Token;
        var connection = Environment.GetEnvironmentVariable("KERNEL_PREVIEW_POSTGRES")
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

        var data = new DbContextOptionsBuilder<KernelDb>().UseNpgsql(connection).Options;
        KernelDb Open(DbContextOptions<KernelDb> options) => PostgresPreviewHosting.CreateShippedContext(options, actor.Type);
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

        var hang = new StalledHeartbeat();
        var watched = new DbContextOptionsBuilder<KernelDb>(data).AddInterceptors(hang).Options;
        var escalated = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failure = new InvalidOperationException("Fixture escalation failed.");
        KernelDb OpenWatched() => Open(watched);
        await using var service = new PostgresPreviewHostedService(OpenWatched, "preview-host",
            actor, message =>
            {
                escalated.TrySetResult(message);
                throw failure;
            }, new() { PollInterval = TimeSpan.FromMilliseconds(25) },
            requests: PostgresPreviewHosting.CreateRequests(OpenWatched, "preview-host", actor.Type));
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

            hang.Arm();
            await hang.Entered.Task.WaitAsync(stop);
            var message = await escalated.Task.WaitAsync(stop);
            if (!message.Contains("heartbeat", StringComparison.Ordinal) || hang.Released.Task.IsCompleted)
                throw new InvalidOperationException("The watchdog did not escalate the stalled owner heartbeat.");
            Console.WriteLine("ok the host watchdog invokes the supplied escalation policy for an entered heartbeat");
            while (service.LastError is null) await Task.Delay(25, stop);
            if (service.LastError != failure)
                throw new InvalidOperationException("The hosted service must report the watchdog loop error.", service.LastError);
            Console.WriteLine("ok the hosted service reports the watchdog loop error");
        }
        finally
        {
            // This fixture records the process-termination policy and releases the synthetic call to leave normally.
            hang.Released.TrySetResult();
        }
        await service.StopAsync(stop);
        return 0;
    }

    private sealed class StalledHeartbeat : DbCommandInterceptor
    {
        private int _armed;
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal void Arm() => Volatile.Write(ref _armed, 1);

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command,
            CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("""INSERT INTO "elsa_engine_node" """, StringComparison.Ordinal) &&
                Interlocked.Exchange(ref _armed, 0) == 1)
            {
                Entered.TrySetResult();
                await Released.Task;
            }
            return result;
        }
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
