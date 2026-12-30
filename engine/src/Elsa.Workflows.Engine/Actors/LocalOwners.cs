using Elsa.Actors.Durable;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>Runs the engine owners of one host and the job workers that they share.</summary>
internal sealed class LocalOwners(IReadOnlyList<IEngineNode> owners, ActorJobHost workers) : IEngineOwner
{
    // Leaves the owners time to stop within the default shutdown timeout of a .NET host, which is 30 seconds.
    private static readonly TimeSpan JobGrace = TimeSpan.FromSeconds(10);

    public async Task StartAsync(CancellationToken token)
    {
        var started = 0;
        try
        {
            for (; started < owners.Count; started++) await owners[started].StartAsync(token);
        }
        catch
        {
            // Do not leave a part of the group owning partitions for a host that failed to start. The owner
            // that failed may have started in part, so it is stopped too. A failing stop must not hide the
            // start failure, and each stop is bounded.
            foreach (var owner in owners.Take(started + 1))
            {
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                try { await owner.StopAsync(limit.Token); }
                catch (Exception) { }
            }
            throw;
        }
    }

    public async Task StopAsync(CancellationToken token)
    {
        await workers.DrainAsync(JobGrace, token);
        await Task.WhenAll(owners.Select(owner => owner.StopAsync(token)));
    }

    public Task RunJobAsync(string reference, CancellationToken abandon) => workers.RunOfferedAsync(reference, abandon);

    public async ValueTask DisposeAsync()
    {
        foreach (var owner in owners.Reverse()) await owner.DisposeAsync();
    }
}
