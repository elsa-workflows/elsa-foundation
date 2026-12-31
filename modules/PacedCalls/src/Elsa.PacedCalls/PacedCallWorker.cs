using System.Collections.Concurrent;
using CShells.Lifecycle;
using Elsa.PacedCalls.Core;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Elsa.PacedCalls;

/// <summary>On every host: one loop per endpoint that starts its calls, one that ends calls that waited too long, one that hands results back and one that measures the backlog.</summary>
internal sealed class PacedCallWorker(IServiceScopeFactory scopes, PersistenceScope tenant, PacedEndpoints endpoints, PacedCallSender sender, EndpointHealth health,
    PacedCallHandBack handBack, BacklogMetrics metrics, TimeProvider time, ILogger<PacedCallWorker> logger)
{
    private const int HandBackCount = 50;
    private static readonly TimeSpan IdleDelay = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ErrorDelay = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan CleanUpInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan MeasureInterval = TimeSpan.FromSeconds(15);

    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<Task, bool> _underWay = new();
    private Task _loops = Task.CompletedTask;

    public async Task StartAsync()
    {
        // A host without a store fails here, with a clear error.
        await RunAsync<IPacedCallStore>(_ => Task.CompletedTask);
        await RunAsync<IPacedCallBacklog>(_ => Task.CompletedTask);
        _loops = Task.WhenAll([HandBackAsync(), ExpireAsync(), MeasureAsync(), .. endpoints.All.Select(StartCallsAsync)]);
    }

    /// <summary>Starts no more calls, and gives those under way the time that the host has left.</summary>
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await _stop.CancelAsync();
        await _loops.WaitAsync(cancellationToken);
        metrics.Show([]);
        await Task.WhenAll(_underWay.Keys).WaitAsync(cancellationToken);
    }

    private Task StartCallsAsync(LocalEndpoint endpoint)
    {
        var cleanedUpAt = time.GetTimestamp();
        return LoopAsync<IPacedCallStore>(async store =>
        {
            if (time.GetElapsedTime(cleanedUpAt) >= CleanUpInterval)
            {
                while (await store.CleanUpAsync(endpoint.Endpoint, _stop.Token) > 0) { }
                cleanedUpAt = time.GetTimestamp();
            }

            var askedAt = time.GetTimestamp();
            if (await store.StartNextAsync(endpoint.Endpoint, _stop.Token) is not { } call)
            {
                if (!await health.CheckAsync(store, endpoint, _stop.Token)) await endpoint.WaitAsync(IdleDelay, _stop.Token);
                return;
            }
            var sending = sender.SendAsync(call, endpoint, askedAt);
            _underWay.TryAdd(sending, true);
            _ = sending.ContinueWith(done => _underWay.TryRemove(done, out _), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            // The gate lets nothing through sooner, but the clean-up goes on.
            await Task.Delay(endpoint.Endpoint.MinInterval < CleanUpInterval ? endpoint.Endpoint.MinInterval : CleanUpInterval, time, _stop.Token);
        });
    }

    private Task HandBackAsync() => LoopAsync<IPacedCallStore>(async store =>
    {
        var finished = await store.TakeFinishedAsync(HandBackCount, _stop.Token);
        await Parallel.ForEachAsync(finished, _stop.Token, async (call, token) =>
        {
            try
            {
                if (await handBack.OfferAsync(call, token)) await RunAsync<IPacedCallStore>(own => own.RemoveAsync(call, token));
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                logger.LogWarning(error, "The result of call {CallId} can't be handed back yet.", call.Id);
            }
        });
        if (finished.Count < HandBackCount) await Task.Delay(IdleDelay, time, _stop.Token);
    });

    // Apart from the hand-back, because it can wait for the gate of an endpoint and results must not.
    private Task ExpireAsync() => LoopAsync<IPacedCallStore>(async store =>
    {
        while (await store.ExpireAsync(_stop.Token) > 0) { }
        await Task.Delay(CleanUpInterval, time, _stop.Token);
    });

    private Task MeasureAsync() => LoopAsync<IPacedCallBacklog>(async backlog =>
    {
        // Shows nothing rather than old values while the store can't be reached.
        IReadOnlyList<EndpointBacklog> endpoints = [];
        try
        {
            if (BacklogMetrics.IsWatched) endpoints = await backlog.GetEndpointsAsync(_stop.Token);
        }
        finally
        {
            metrics.Show(endpoints);
        }
        await Task.Delay(MeasureInterval, time, _stop.Token);
    });

    private async Task LoopAsync<TStore>(Func<TStore, Task> step) where TStore : notnull
    {
        // Lets the host start while the loops look for work.
        await Task.Yield();
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await RunAsync(step);
            }
            catch (Exception) when (_stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "Paced calls can't reach their store and will try again.");
                await Task.Delay(ErrorDelay, time, _stop.Token).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private async Task RunAsync<TStore>(Func<TStore, Task> step) where TStore : notnull
    {
        await using var scope = await scopes.CreateAsyncScopeAsync(tenant);
        await step(scope.ServiceProvider.GetRequiredService<TStore>());
    }
}

internal sealed class StartPacedCalls(PacedCallWorker worker) : IShellInitializer
{
    public Task InitializeAsync(CancellationToken cancellationToken) => worker.StartAsync();
}

internal sealed class StopPacedCalls(PacedCallWorker worker) : IShellTerminator
{
    public Task TerminateAsync(CancellationToken cancellationToken) => worker.StopAsync(cancellationToken);
}
