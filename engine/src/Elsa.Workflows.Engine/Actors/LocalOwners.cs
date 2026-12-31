using System.Diagnostics;
using Elsa.Actors.Durable;
using Elsa.Workflows.Engine.Durable;
using Microsoft.Extensions.Logging;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>Runs the engine owners of one host and the job workers that they share.</summary>
internal sealed class LocalOwners(IReadOnlyList<IEngineNode> owners, ActorJobHost workers, EngineOwnerSettings settings) : IEngineOwner
{
    private readonly ILogger _logger = settings.Logs.CreateLogger<LocalOwners>();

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
        var began = Stopwatch.GetTimestamp();
        _logger.LogInformation("The workflow engine stops. Background jobs in progress: {Jobs}.", workers.Running);
        if (await workers.DrainAsync(settings.Jobs.StopGrace, token) is > 0 and var cancelled)
            _logger.LogWarning("Background jobs cancelled because they did not finish within {DurationMs} ms: {Jobs}. They run again.", ElapsedMs(), cancelled);
        await Task.WhenAll(owners.Select(owner => owner.StopAsync(token)));
        _logger.LogInformation("The workflow engine stopped in {DurationMs} ms and released its workflows.", ElapsedMs());

        long ElapsedMs() => (long)Stopwatch.GetElapsedTime(began).TotalMilliseconds;
    }

    public Task RunJobAsync(string reference, CancellationToken abandon) => workers.RunOfferedAsync(reference, abandon);

    public async ValueTask DisposeAsync()
    {
        foreach (var owner in owners.Reverse()) await owner.DisposeAsync();
    }
}
