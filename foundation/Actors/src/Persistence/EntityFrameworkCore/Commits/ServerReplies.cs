using System.Collections.Concurrent;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>Routes live replies directly between nodes that share this host.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class LocalReplyNodes
{
    internal ConcurrentDictionary<string, NodeSignals> Nodes { get; } = [];
}

/// <summary>Routes an owner's replies to local callers or the relay listening on the store.</summary>
[System.Diagnostics.CodeAnalysis.Experimental("ELSAEXP001")]
public sealed class ServerReplies(string node, HeldRootRequests edge, LocalReplyNodes local) : IReplyTransport
{
    private string Node => node;
    private ReplyRelay? _liveReplies;

    public void Send(string destination, Reply reply)
    {
        if (destination == Node) edge.Send(destination, reply);
        // Only a reset on the receiving node ends its wait. The durable route can follow a remote handoff.
        else if (reply is not { Key: "lost", Channel: null, Error: "lost" })
            Volatile.Read(ref _liveReplies)?.Send(destination, reply);
    }

    internal Task<ReplyRelay> OpenLiveRepliesAsync(Func<ActorDb> create, Action<Exception> onFault, CancellationToken token) =>
        ReplyRelay.OpenAsync(create, Node, local.Nodes, reply => edge.Send(Node, reply), () => edge.Pending.HasOpen, onFault, token);

    internal void AttachLiveReplies(ReplyRelay relay)
    {
        if (Interlocked.CompareExchange(ref _liveReplies, relay, null) is not null)
            throw new InvalidOperationException("The reply edge already has a listening owner.");
    }

    internal void DetachLiveReplies(ReplyRelay relay) => Interlocked.CompareExchange(ref _liveReplies, null, relay);
}
