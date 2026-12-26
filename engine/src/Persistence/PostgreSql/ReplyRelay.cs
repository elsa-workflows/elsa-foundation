using System.Collections.Concurrent;
using System.Threading.Channels;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.PostgreSql;

/// <summary>
/// Carries live replies between nodes. The runtime calls <see cref="Send"/> only once the reply may be released. The engine does not
/// depend on it: a reply that is lost on the way leaves its caller waiting until the deadline.
/// </summary>
internal abstract class ReplyRelay(Action<Exception>? onFault)
{
    private sealed record Outbound(string Node, Reply Reply);

    private readonly Channel<Outbound> _queue = Channel.CreateBounded<Outbound>(
        new BoundedChannelOptions(64) { SingleReader = true, FullMode = BoundedChannelFullMode.Wait });
    private readonly TaskCompletionSource _published = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _closing;

    /// <summary>The relay of the database that <paramref name="create"/> opens.</summary>
    /// <param name="local">The nodes in this process, for a relay that reaches them directly.</param>
    /// <param name="awaitsReply">Whether a caller on this node waits for a reply that another node may send.</param>
    internal static async Task<ReplyRelay> OpenAsync(Func<EngineDb> create, string node, ConcurrentDictionary<string, NodeSignals> local,
        Action<Reply> receive, Func<bool> awaitsReply, Action<Exception>? onFault, CancellationToken token)
    {
        bool notifies;
        await using (var db = create()) notifies = db.Database.IsNpgsql();
        return notifies ? await PostgresReplyRelay.OpenAsync(create, node, receive, onFault, token)
            : new NodeSignals(create, node, local, receive, awaitsReply, onFault);
    }

    /// <summary>Completes when the relay receives the replies to this node.</summary>
    internal abstract Task ReadyAsync(CancellationToken token);

    /// <summary>Receives the replies to this node until <paramref name="token"/> stops it.</summary>
    protected abstract Task ReceiveAsync(CancellationToken token);

    protected abstract Task PublishAsync(string node, Reply reply, CancellationToken token);

    internal virtual void Send(string destination, Reply reply)
    {
        if (!_queue.Writer.TryWrite(new(destination, reply)) && Volatile.Read(ref _closing) == 0)
            Report(new IOException("The queue of live replies is full."));
    }

    internal async Task FlushAsync(CancellationToken kill)
    {
        Complete();
        using var bound = CancellationTokenSource.CreateLinkedTokenSource(kill);
        bound.CancelAfter(TimeSpan.FromSeconds(2));
        try { await _published.Task.WaitAsync(bound.Token); }
        catch (OperationCanceledException) when (bound.IsCancellationRequested)
        {
            if (!kill.IsCancellationRequested) Report(new TimeoutException("The live replies did not drain before shutdown."));
        }
    }

    internal async Task RunAsync(CancellationToken token)
    {
        try { await Task.WhenAll(ReceiveAsync(token), PublishAllAsync(token)); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            Complete();
            while (_queue.Reader.TryRead(out _)) { }
        }
    }

    private void Complete()
    {
        Interlocked.Exchange(ref _closing, 1);
        _queue.Writer.TryComplete();
    }

    private async Task PublishAllAsync(CancellationToken token)
    {
        try
        {
            await foreach (var outgoing in _queue.Reader.ReadAllAsync(token))
            {
                try { await PublishAsync(outgoing.Node, outgoing.Reply, token); }
                catch (Exception error)
                {
                    if (!token.IsCancellationRequested) Report(error);
                }
            }
        }
        finally { _published.TrySetResult(); }
    }

    protected void Report(Exception error)
    {
        try { onFault?.Invoke(error); }
        catch (Exception) { }
    }
}
