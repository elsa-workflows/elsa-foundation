using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace Elsa.Endurance.Cluster;

/// <summary>The network between one host and PostgreSQL: a TCP proxy that can lose its connections or stop moving bytes.</summary>
internal sealed class DatabaseLink : IDisposable
{
    private readonly ConcurrentDictionary<Socket, byte> _sockets = new();
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly int _databasePort;
    private volatile bool _cut;
    private volatile bool _disposed;
    private volatile TaskCompletionSource _flowing = Completed();

    public DatabaseLink(int databasePort)
    {
        _databasePort = databasePort;
        _listener.Start(backlog: 512);
        _ = AcceptAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    /// <summary>Breaks every connection and refuses new ones.</summary>
    public void Cut()
    {
        _cut = true;
        foreach (var socket in _sockets.Keys) Reset(socket);
    }

    /// <summary>Keeps the connections open, but no byte arrives: what a host sees when a network drops packets.</summary>
    public void Freeze() => _flowing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Restore()
    {
        _cut = false;
        _flowing.TrySetResult();
    }

    public void Dispose()
    {
        _disposed = true;
        _listener.Dispose();
        Cut();
        _flowing.TrySetResult();
    }

    private async Task AcceptAsync()
    {
        while (!_disposed)
        {
            try { _ = ServeAsync(await _listener.AcceptSocketAsync()); }
            catch (Exception failed) when (failed is SocketException or ObjectDisposedException) { await Task.Delay(TimeSpan.FromMilliseconds(100)); }
        }
    }

    private async Task ServeAsync(Socket host)
    {
        var database = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        host.NoDelay = true;
        _sockets[host] = _sockets[database] = 0;
        try
        {
            if (_cut) return;
            await database.ConnectAsync(IPAddress.Loopback, _databasePort);
            await Task.WhenAny(PumpAsync(host, database), PumpAsync(database, host));

            // A silent network doesn't tell one side that the other one closed the connection either.
            await _flowing.Task;
        }
        catch (Exception broken) when (broken is SocketException or ObjectDisposedException) { }
        finally
        {
            Reset(host);
            Reset(database);
        }
    }

    private async Task PumpAsync(Socket from, Socket to)
    {
        var buffer = new byte[64 * 1024];
        try
        {
            while (await from.ReceiveAsync(buffer) is var count and > 0)
            {
                await _flowing.Task;
                for (var sent = 0; sent < count;) sent += await to.SendAsync(buffer.AsMemory(sent, count - sent));
            }
        }
        catch (Exception broken) when (broken is SocketException or ObjectDisposedException) { }
    }

    private void Reset(Socket socket)
    {
        if (!_sockets.TryRemove(socket, out _)) return;
        socket.LingerState = new LingerOption(true, 0);
        socket.Dispose();
    }

    private static TaskCompletionSource Completed()
    {
        var source = new TaskCompletionSource();
        source.SetResult();
        return source;
    }
}
