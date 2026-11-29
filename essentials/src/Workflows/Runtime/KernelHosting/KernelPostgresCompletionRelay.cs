using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using Elsa.Workflows.Runtime.KernelHost;
using Npgsql;

namespace Elsa.Workflows.Runtime.KernelHosting;

/// <summary>Best-effort committed completion hints between hosts sharing the same physical PostgreSQL store.</summary>
internal sealed class KernelPostgresCompletionRelay(string connectionString, KernelRunCompletionSignals completions, TimeProvider clock)
{
    private static readonly TimeSpan Retry = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan Gather = TimeSpan.FromMilliseconds(2);
    private const int MaximumBatch = 128;
    private readonly Channel<string> _pending = Channel.CreateBounded<string>(new BoundedChannelOptions(4096)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true
    });

    internal void Publish(string tenant, string reference) => _pending.Writer.TryWrite(tenant + "\n" + reference);

    internal Task RunAsync(CancellationToken stop) => Task.WhenAll(ListenAsync(stop), SendAsync(stop));

    private async Task ListenAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var connection = NewConnection("elsa-completion-listener");
                await connection.OpenAsync(stop);
                var topic = await TopicAsync(connection, stop);
                connection.Notification += (_, notice) =>
                {
                    if (!string.Equals(notice.Channel, topic, StringComparison.Ordinal)) return;
                    var separator = notice.Payload.IndexOf('\n');
                    if (separator > 0 && separator < notice.Payload.Length - 1)
                        completions.Pulse(notice.Payload[..separator], notice.Payload[(separator + 1)..]);
                };
                await using var listen = new NpgsqlCommand("LISTEN " + topic, connection);
                await listen.ExecuteNonQueryAsync(stop);
                while (!stop.IsCancellationRequested) await connection.WaitAsync(stop);
            }
            catch (Exception error) when (error is NpgsqlException or TimeoutException)
            {
                await Task.Delay(Retry, clock, stop);
            }
        }
    }

    private async Task SendAsync(CancellationToken stop)
    {
        while (await _pending.Reader.WaitToReadAsync(stop))
        {
            try
            {
                await using var connection = NewConnection("elsa-completion-sender");
                await connection.OpenAsync(stop);
                var topic = await TopicAsync(connection, stop);
                await using var send = new NpgsqlCommand("""
                    SELECT pg_catalog.pg_notify($1, payload) FROM unnest($2::text[]) AS pending(payload)
                    """, connection);
                send.Parameters.Add(new NpgsqlParameter<string> { TypedValue = topic });
                var payloads = new NpgsqlParameter<string[]> { TypedValue = [] };
                send.Parameters.Add(payloads);
                while (await _pending.Reader.WaitToReadAsync(stop))
                {
                    await Task.Delay(Gather, clock, stop);
                    var batch = new List<string>(MaximumBatch);
                    while (batch.Count < MaximumBatch && _pending.Reader.TryRead(out var item))
                        batch.Add(item);
                    payloads.TypedValue = batch.ToArray();
                    await send.ExecuteNonQueryAsync(stop);
                }
            }
            catch (Exception error) when (error is NpgsqlException or TimeoutException)
            {
                // A lost hint must not enter the workflow commit, or delay reconciliation by the caller.
                await Task.Delay(Retry, clock, stop);
            }
        }
    }

    private NpgsqlConnection NewConnection(string applicationName) =>
        new(new NpgsqlConnectionStringBuilder(connectionString)
        {
            ApplicationName = applicationName,
            Pooling = false,
            Multiplexing = false,
            Enlist = false,
            KeepAlive = 5
        }.ConnectionString);

    private static async Task<string> TopicAsync(NpgsqlConnection connection, CancellationToken token)
    {
        await using var command = new NpgsqlCommand("SELECT pg_catalog.current_schema()", connection);
        var schema = await command.ExecuteScalarAsync(token) as string ?? "";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(schema)))[..24].ToLowerInvariant();
        return "elsa_completion_" + hash;
    }
}
