using Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Testing;

/// <summary>Drives a physical relay with an empty local node directory, so replies cross the database.</summary>
public sealed class ObservedRelay
{
    private readonly ReplyRelay _relay;
    private ObservedRelay(ReplyRelay relay) => _relay = relay;

    public static async Task<ObservedRelay> OpenAsync(Func<ActorDb> create, string node,
        Action<Reply> receive, Func<bool> awaitsReply, Action<Exception>? onFault, CancellationToken token) =>
        new(await ReplyRelay.OpenAsync(create, node, [], receive, awaitsReply, onFault, token));

    public Task ReadyAsync(CancellationToken token) => _relay.ReadyAsync(token);
    public void Send(string destination, Reply reply) => _relay.Send(destination, reply);
    public Task FlushAsync(CancellationToken token) => _relay.FlushAsync(token);
    public Task RunAsync(CancellationToken token) => _relay.RunAsync(token);
}
