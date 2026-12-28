using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Elsa.Actors.Addressing;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Partitions;

namespace Elsa.Workflows.Engine.Persistence.Server;

/// <summary>
/// Lets nodes reach each other on a database that can't notify its clients. A node writes a row for another node, and every node reads and
/// deletes its own rows. The rows are hints and live replies: the engine works without them, only later. Nodes in one process need no rows.
/// </summary>
/// <param name="local">The nodes in this process, by name. This one joins them while it runs.</param>
internal sealed class NodeSignals(Func<EngineDb> create, string node, ConcurrentDictionary<string, NodeSignals> local, Action<Reply> receive,
    Func<bool> awaitsReply, Action<Exception>? onFault) : ReplyRelay(onFault), IWakeSignal
{
    private const int Page = 100;

    // A node that hears nothing looks less often, but still more often than it looks for work by itself.
    private static readonly TimeSpan Fastest = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan Slowest = TimeSpan.FromMilliseconds(400);

    private readonly NodeSignalStore _store = new(create, node);
    private readonly InProcessWakeSignal _woken = new();
    private readonly Channel<int> _wakes = Channel.CreateBounded<int>(new BoundedChannelOptions(256)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true
    });

    internal override Task ReadyAsync(CancellationToken token) => Task.CompletedTask;

    public void Listen(Action<InstanceRef> woken) => _woken.Listen(woken);

    public void Send(InstanceRef actor)
    {
        foreach (var neighbour in local.Values) neighbour._woken.Send(actor);
        _wakes.Writer.TryWrite(actor.Partition);
    }

    internal override void Send(string destination, Reply reply)
    {
        if (local.TryGetValue(destination, out var neighbour)) neighbour.Receive(reply);
        else base.Send(destination, reply);
    }

    protected override async Task ReceiveAsync(CancellationToken token)
    {
        local[node] = this;
        try { await Task.WhenAll(ReadAsync(token), WakeOwnersAsync(token)); }
        finally { local.TryRemove(new(node, this)); }
    }

    protected override Task PublishAsync(string destination, Reply reply, CancellationToken token) =>
        _store.SendReplyAsync(destination, Encoding.UTF8.GetString(ReplyContent.Write(reply)), token);

    private async Task ReadAsync(CancellationToken token)
    {
        var pause = Fastest;
        while (!token.IsCancellationRequested)
        {
            try
            {
                var signals = await _store.TakeAsync(Page, token);
                foreach (var signal in signals) Receive(signal);
                if (signals.Count == Page) continue;
                pause = signals.Count > 0 || awaitsReply() ? Fastest : TimeSpan.FromTicks(Math.Min(pause.Ticks * 2, Slowest.Ticks));
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                Report(error);
                pause = Slowest;
            }
            await Task.Delay(pause, token);
        }
    }

    private void Receive(NodeSignal signal)
    {
        if (signal.Partition is { } partition) _woken.Send(InstanceRef.In(partition, "wake"));
        else
            try
            {
                if (ReplyContent.Read(Encoding.UTF8.GetBytes(signal.Reply!)) is { } reply) Receive(reply);
            }
            catch (Exception error) when (error is JsonException or InvalidOperationException or FormatException)
            {
                Report(new InvalidDataException("A live reply could not be read.", error));
            }
    }

    private void Receive(Reply reply) => receive(reply);

    private async Task WakeOwnersAsync(CancellationToken token)
    {
        while (await _wakes.Reader.WaitToReadAsync(token))
        {
            var partitions = new HashSet<int>();
            while (_wakes.Reader.TryRead(out var partition)) partitions.Add(partition);
            try { await _store.WakeOwnersAsync(partitions, local.Keys, token); }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                Report(error);
                await Task.Delay(Slowest, token);
            }
        }
    }
}
