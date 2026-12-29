using System.Security.Cryptography;
using System.Text.Json;
using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Elsa.Workflows.Engine.Persistence.Server;

/// <summary>
/// Carries live replies through a PostgreSQL listener, without storing them. A disconnected receiver has no replay to catch up.
/// </summary>
internal sealed class PostgresReplyRelay(Func<EngineDb> create, string node, PostgresReplyFrames frames,
    Action<Reply> receive, Action<Exception>? onFault = null) : ReplyRelay(onFault)
{
    private readonly TaskCompletionSource _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal static async Task<PostgresReplyRelay> OpenAsync(Func<EngineDb> create, string node,
        Action<Reply> receive, Action<Exception>? onFault, CancellationToken token)
    {
        byte[] issuer;
        await using (var store = await StoreTransaction.OpenAsync(create, token, readOnly: true)) issuer = store.Issuer.Key;
        try
        {
            if (issuer.Length != 32) throw new StoreFormatException("The live reply carrier needs a valid store issuer.");
            var key = HMACSHA256.HashData(issuer, "elsa/engine/postgresql/live-replies/v1"u8);
            return new(create, node, new(key), receive, onFault);
        }
        finally { CryptographicOperations.ZeroMemory(issuer); }
    }

    internal override Task ReadyAsync(CancellationToken token) => _ready.Task.WaitAsync(token);

    protected override async Task ReceiveAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                var channel = frames.Channel(node);
                await using var connection = await CreateListenerAsync(token);
                await connection.OpenAsync(token);
                using var reader = frames.Open(channel);
                connection.Notification += OnNotification;
                try
                {
                    // Derivation yields only ASCII letters, digits and underscores. LISTEN takes an identifier.
                    await using var listen = new NpgsqlCommand("LISTEN " + channel, connection);
                    await listen.ExecuteNonQueryAsync(token);
                    _ready.TrySetResult();
                    while (!token.IsCancellationRequested) await connection.WaitAsync(token);
                }
                finally { connection.Notification -= OnNotification; }

                void OnNotification(object sender, NpgsqlNotificationEventArgs args)
                {
                    if (!string.Equals(args.Channel, channel, StringComparison.Ordinal)) return;
                    try
                    {
                        if (reader.Read(args.Payload) is { } reply) receive(reply);
                    }
                    catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
                    {
                        Report(new InvalidDataException("The live PostgreSQL reply carrier could not read a message.", error));
                    }
                }
            }
            catch (Exception) when (token.IsCancellationRequested) { break; }
            catch (Exception error)
            {
                if (_ready.TrySetException(error)) return;
                Report(error);
                try { await Task.Delay(TimeSpan.FromMilliseconds(250), token); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
            }
        }
        _ready.TrySetCanceled(token);
    }

    private async Task<NpgsqlConnection> CreateListenerAsync(CancellationToken token)
    {
        await using var db = create();
        var source = (NpgsqlConnection)db.Database.GetDbConnection();
        var settings = new NpgsqlConnectionStringBuilder(source.ConnectionString) { Pooling = false, Multiplexing = false };
        return await source.CloneWithAsync(settings.ConnectionString, token);
    }

    protected override async Task PublishAsync(string destination, Reply reply, CancellationToken token)
    {
        var channel = frames.Channel(destination);
        var payloads = frames.Encode(channel, reply);
        token.ThrowIfCancellationRequested();
        await using var db = create();
        await db.Database.OpenConnectionAsync(token);
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        // Keep all chunks for one reply in one transaction, in send order. The owner checkpoint
        // never joins this transaction, so sending or losing the reply cannot move its fence.
        await using var transaction = await connection.BeginTransactionAsync(token);
        await using var batch = new NpgsqlBatch(connection, transaction);
        foreach (var payload in payloads)
        {
            var command = new NpgsqlBatchCommand("SELECT pg_catalog.pg_notify($1, $2)");
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = channel });
            command.Parameters.Add(new NpgsqlParameter<string> { TypedValue = payload });
            batch.BatchCommands.Add(command);
        }
        await batch.ExecuteNonQueryAsync(token);
        await transaction.CommitAsync(token);
    }
}
