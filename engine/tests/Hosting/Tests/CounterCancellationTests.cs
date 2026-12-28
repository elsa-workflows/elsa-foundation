using Elsa.Actors.Hosting;
using System.Text.Json;
using Elsa.Actors.Core;
using Elsa.Actors.Counter;
using Elsa.Workflows.Engine.Core;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class CounterCancellationTests
{
    [Fact]
    public async Task Terminating_a_counter_clears_its_pending_timer_without_parking_it()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        var folder = Directory.CreateTempSubdirectory("elsa-counter-");
        try
        {
            var path = Path.Join(folder.FullName, "engine.db");
            var tenant = EmbeddedActorTenant.Bind("default");
            var counter = new CounterActor(delayMilliseconds: 60_000);
            var store = new SqliteEmbeddedFoundation(path, "counter-owner", counter.Type);
            await store.PrepareStoreAsync((connection, stop) =>
                EngineMigrations.ApplyAsync("Sqlite", connection, new(), cancellationToken: stop), token);
            await using var owner = store.CreateHostedService(counter, reason => throw new InvalidOperationException(reason));
            await owner.StartAsync(token);
            var reads = store.CreateReads();
            var states = Assert.IsAssignableFrom<IActorCommittedStateReads>(reads);
            var ingress = await store.OpenIngressAsync(token);
            var start = await ingress.SendAsync(tenant, new Target.Start(new(counter.Type, "counter")), "start", Kinds.Start, cancellationToken: token);
            Assert.Equal(AdmissionOutcome.Accepted, start.Outcome);
            var actor = Assert.IsType<ActorRef>(start.Actor);
            var running = await WaitForAsync(ActorStatus.Running);
            var view = Assert.IsType<ActorView>(await reads.GetAsync(tenant, actor, token));
            var timer = Assert.Single(counter.RestoreWaits(view.Header, running).Timers);
            Assert.Equal(timer.Due, Assert.Single(await TimerDeadlinesAsync()));

            var operators = await store.OpenIngressWithOperatorsAsync((scope, target, kind) =>
                scope.Tenant == tenant.Tenant && !scope.IsHostIsolated && target == actor && kind == Kinds.Terminate, token);
            var command = new OperatorCommand(Assert.IsType<string>(view.Selection), ExpectedTarget: actor);
            var stop = await operators.SendAsync(tenant, new Target.Ref(actor), "stop", Kinds.Terminate,
                JsonSerializer.Serialize(command), cancellationToken: token);
            Assert.Equal(AdmissionOutcome.Accepted, stop.Outcome);

            var cancelled = await WaitForAsync(ActorStatus.Cancelled);
            var ended = Assert.IsType<ActorView>(await reads.GetAsync(tenant, actor, token));
            Assert.Empty(counter.RestoreWaits(ended.Header, cancelled).Timers);
            Assert.Empty(await TimerDeadlinesAsync());
            await owner.StopAsync(token);

            async Task<string> WaitForAsync(ActorStatus status)
            {
                while (true)
                {
                    Assert.Null(owner.LastError);
                    var checkpoint = await states.ReadCommittedStateAsync(tenant, actor, token);
                    if (checkpoint is { State: { } state })
                    {
                        Assert.False(checkpoint.Parked, $"The counter parked while waiting for {status}.");
                        if (checkpoint.Status == status) return state;
                        Assert.Equal(ActorStatus.Running, checkpoint.Status);
                    }
                    await Task.Delay(20, token);
                }
            }

            // Public inbox reads show outside inputs. Private timers live in the delivery table.
            async Task<List<long>> TimerDeadlinesAsync()
            {
                await using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
                await connection.OpenAsync(token);
                await using var command = connection.CreateCommand();
                command.CommandText = """SELECT "Due" FROM "elsa_engine_message" WHERE "Due" > 0 AND "Done" = 0""";
                await using var rows = await command.ExecuteReaderAsync(token);
                var deadlines = new List<long>();
                while (await rows.ReadAsync(token)) deadlines.Add(rows.GetInt64(0));
                return deadlines;
            }
        }
        finally { folder.Delete(recursive: true); }
    }
}
