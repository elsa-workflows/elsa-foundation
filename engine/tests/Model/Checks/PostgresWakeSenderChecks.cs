using System.Collections.Concurrent;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Npgsql;

namespace Elsa.Workflows.Engine.Model.Checks;

// The wake sender keeps one session open across bursts and replaces it after a failure without losing the hint.
internal static class PostgresWakeSenderChecks
{
    private const int Partitions = 4;

    internal static async Task<int> RunAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var connection = Environment.GetEnvironmentVariable("ENGINE_PREVIEW_POSTGRES")
            ?? throw new InvalidOperationException("Set ENGINE_PREVIEW_POSTGRES to a PostgreSQL qualification database.");
        var received = new ConcurrentQueue<int>();
        var signal = new PostgresWakeSignal(connection, Partitions);
        signal.Listen(actor => received.Enqueue(actor.Partition));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        var running = signal.RunAsync(stop.Token);
        await using var observer = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(connection)
            { ApplicationName = "wake-sender-observer", Pooling = false }.ConnectionString);
        await observer.OpenAsync(token);

        // LISTEN takes effect when it commits and earlier notifications are not replayed: wait until it has run.
        await UntilAsync(async () =>
        {
            await using var command = new NpgsqlCommand("""
                SELECT count(*) FROM pg_catalog.pg_stat_activity
                WHERE datname = current_database() AND application_name = 'elsa-engine-wake-listener'
                    AND state = 'idle' AND query = 'LISTEN elsa_engine_wake'
                """, observer);
            return (long)(await command.ExecuteScalarAsync(token))! == 1;
        }, "the listener session is listening");
        await SendAndReceiveAsync(1, "the first burst is delivered");
        var first = await SenderAsync();
        Require(first is not null, "the sender session stays open after its burst drains");

        await Task.Delay(200, token);
        await SendAndReceiveAsync(2, "a later burst is delivered");
        Require(await SenderAsync() == first && await CountAsync("elsa-engine-wake-sender") == 1,
            "a later burst reuses the open sender session");

        await using (var terminate = new NpgsqlCommand("SELECT pg_terminate_backend($1)", observer))
        {
            terminate.Parameters.Add(new NpgsqlParameter<int> { TypedValue = first!.Value });
            await terminate.ExecuteScalarAsync(token);
        }
        await UntilAsync(async () => await CountAsync("elsa-engine-wake-sender") == 0, "the sender session is terminated");
        await SendAndReceiveAsync(3, "the hint sent after the sender session died is delivered");
        var replaced = await SenderAsync();
        Require(replaced is not null && replaced != first, "a new sender session replaces the terminated one");
        Require(!running.IsCompleted, "a sender failure does not stop the wake signal");

        await stop.CancelAsync();
        try { await running; }
        catch (OperationCanceledException) { }
        await UntilAsync(async () => await CountAsync("elsa-engine-wake-sender") == 0, "stopping closes the sender session");
        Console.WriteLine("pg-wake-sender passed");
        return 0;

        async Task SendAndReceiveAsync(int partition, string witness)
        {
            received.Clear();
            signal.Send(InstanceRef.In(partition, "wake"));
            await UntilAsync(() => Task.FromResult(received.Contains(partition)), witness);
        }

        async Task<long> CountAsync(string application)
        {
            await using var command = new NpgsqlCommand("""
                SELECT count(*) FROM pg_catalog.pg_stat_activity
                WHERE datname = current_database() AND application_name = $1
                """, observer);
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = application });
            return (long)(await command.ExecuteScalarAsync(token))!;
        }

        async Task<int?> SenderAsync()
        {
            await using var command = new NpgsqlCommand("""
                SELECT pid FROM pg_catalog.pg_stat_activity
                WHERE datname = current_database() AND application_name = 'elsa-engine-wake-sender'
                """, observer);
            return await command.ExecuteScalarAsync(token) as int?;
        }

        async Task UntilAsync(Func<Task<bool>> condition, string witness)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!await condition())
            {
                if (DateTime.UtcNow > deadline) throw new InvalidOperationException("Timed out: " + witness);
                await Task.Delay(20, token);
            }
            Console.WriteLine("ok " + witness);
        }
    }

    private static void Require(bool ok, string witness)
    {
        if (!ok) throw new InvalidOperationException(witness);
        Console.WriteLine("ok " + witness);
    }
}
