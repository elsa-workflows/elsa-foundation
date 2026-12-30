using System.Globalization;
using System.Threading.Channels;
using Npgsql;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// A best-effort PostgreSQL transport for the built-in runtime. It sends a virtual partition number after admission
/// has committed. Separate sessions and a bounded queue keep notification failures outside the inbox transaction.
/// Hints are best effort; the periodic poll recovers a lost one.
/// </summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class PostgresWakeSignal : IWakeSignal
{
    private const string Topic = "elsa_engine_wake";
    private static readonly TimeSpan Retry = TimeSpan.FromMilliseconds(250);
    private readonly int _partitions;
    private readonly string _listener;
    private readonly string _sender;
    private readonly IWakeSignal _received = IWakeSignal.InProcess();
    private readonly Channel<int> _pending = Channel.CreateBounded<int>(new BoundedChannelOptions(256)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
    });
    private readonly Action<Exception>? _onError;
    private int _started;

    /// <param name="onError">Told each failure of the listening or the sending session. The signal retries on its own;
    /// without this a node that cannot listen (wrong credentials, a pooler that does not pass notifications) would
    /// fall back to its periodic poll and say nothing.</param>
    public PostgresWakeSignal(string connectionString, int partitions, Action<Exception>? onError = null)
    {
        _onError = onError;
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(partitions);
        _partitions = partitions;
        var connection = new NpgsqlConnectionStringBuilder(connectionString)
        {
            ApplicationName = "elsa-engine-wake-listener",
            Pooling = false,
            Multiplexing = false,
            Enlist = false,
            KeepAlive = 5,
        };
        _listener = connection.ConnectionString;
        connection.ApplicationName = "elsa-engine-wake-sender";
        _sender = connection.ConnectionString;
    }

    public void Listen(Action<InstanceRef> woken) => _received.Listen(woken);

    public void Send(InstanceRef actor)
    {
        var partition = actor.Partition;
        if ((uint)partition < (uint)_partitions) _pending.Writer.TryWrite(partition);
    }

    /// <summary>Run beside one runtime node and stop with that node.</summary>
    public Task RunAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException("A wake signal belongs to one runtime node.");
        return Task.WhenAll(ReceiveAsync(cancellationToken), PublishAsync(cancellationToken));
    }

    private async Task ReceiveAsync(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var connection = new NpgsqlConnection(_listener);
                connection.Notification += Receive;
                await connection.OpenAsync(stop);
                await using var listen = new NpgsqlCommand("LISTEN " + Topic, connection);
                await listen.ExecuteNonQueryAsync(stop);
                while (!stop.IsCancellationRequested) await connection.WaitAsync(stop);
            }
            catch (Exception error) when (error is NpgsqlException or TimeoutException)
            {
                _onError?.Invoke(error);
                await Task.Delay(Retry, stop);
            }
        }
    }

    private void Receive(object sender, NpgsqlNotificationEventArgs notice)
    {
        if (notice.Channel == Topic &&
            int.TryParse(notice.Payload, NumberStyles.None, CultureInfo.InvariantCulture, out var partition) &&
            (uint)partition < (uint)_partitions)
        {
            // The built-in runtime uses the reference only to route the hint to a partition.
            _received.Send(InstanceRef.In(partition, "wake"));
        }
    }

    // One sender session stays open across bursts. A failure closes it; the next burst opens a new one.
    private async Task PublishAsync(CancellationToken stop)
    {
        Sender? sender = null;
        int? unsent = null;
        try
        {
            while (unsent is not null || await _pending.Reader.WaitToReadAsync(stop))
            {
                if (sender is { IsOpen: false })
                {
                    await sender.DisposeAsync();
                    sender = null;
                }
                var reused = sender is not null;
                try
                {
                    sender ??= await Sender.OpenAsync(_sender, stop);
                    if (unsent is { } first)
                    {
                        await sender.SendAsync(first, stop);
                        unsent = null;
                    }
                    while (_pending.Reader.TryRead(out var partition))
                    {
                        unsent = partition;
                        await sender.SendAsync(partition, stop);
                        unsent = null;
                    }
                }
                catch (Exception error) when (error is NpgsqlException or TimeoutException)
                {
                    if (sender is not null) await sender.DisposeAsync();
                    sender = null;
                    // A session kept open while idle can be gone at its next use: resend once on a new session.
                    if (reused) continue;
                    _onError?.Invoke(error);
                    unsent = null;
                    await Task.Delay(Retry, stop);
                }
            }
        }
        finally
        {
            if (sender is not null) await sender.DisposeAsync();
        }
    }

    private sealed class Sender : IAsyncDisposable
    {
        private readonly NpgsqlConnection _connection;
        private readonly NpgsqlCommand _command;
        private readonly NpgsqlParameter<string> _payload = new() { TypedValue = "" };

        private Sender(NpgsqlConnection connection)
        {
            _connection = connection;
            _command = new NpgsqlCommand("SELECT pg_notify('" + Topic + "', $1)", connection);
            _command.Parameters.Add(_payload);
        }

        internal bool IsOpen => _connection.FullState == System.Data.ConnectionState.Open;

        internal static async Task<Sender> OpenAsync(string connectionString, CancellationToken stop)
        {
            var connection = new NpgsqlConnection(connectionString);
            try
            {
                await connection.OpenAsync(stop);
                return new Sender(connection);
            }
            catch
            {
                await connection.DisposeAsync();
                throw;
            }
        }

        internal Task SendAsync(int partition, CancellationToken stop)
        {
            _payload.TypedValue = partition.ToString(CultureInfo.InvariantCulture);
            return _command.ExecuteNonQueryAsync(stop);
        }

        public async ValueTask DisposeAsync()
        {
            await _command.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
