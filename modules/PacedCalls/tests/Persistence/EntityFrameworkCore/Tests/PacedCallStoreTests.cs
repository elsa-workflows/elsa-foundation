using System.Collections.Concurrent;
using Elsa.PacedCalls.Core;
using Elsa.Persistence.Core.Extensions;
using Elsa.Persistence.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore.Tests;

public interface IPacedCallDatabase
{
    string Provider { get; }
    string ConnectionString { get; }
    string? SkipReason { get; }
}

/// <summary>What the store promises on every database. Each host in a test has its own services and connections.</summary>
public abstract partial class PacedCallStoreTests(IPacedCallDatabase database) : IAsyncLifetime
{
    private static readonly CallResult Accepted = CallResult.Accepted(null);
    private static readonly CallResult Unavailable = CallResult.Unavailable("503");

    private readonly List<ServiceProvider> _hosts = [];
    private readonly PacedEndpoint _endpoint = new() { Name = $"orders-{Guid.NewGuid():N}", MaxParallelCalls = 3, RetryDelay = new(TimeSpan.Zero, 1, TimeSpan.Zero) };

    public async Task InitializeAsync()
    {
        if (database.SkipReason is not null) return;
        await using var scope = Host().CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PacedCallsDbContext>().Database.MigrateAsync();
    }

    public async Task DisposeAsync()
    {
        foreach (var host in _hosts) await host.DisposeAsync();
    }

    [SkippableFact]
    public async Task A_call_that_several_hosts_add_at_once_is_added_once()
    {
        var added = await Task.WhenAll(Stores(8).Select(store => store.AddAsync(New("same"), _endpoint)));

        Assert.Single(added, isNew => isNew);
    }

    [SkippableFact]
    public async Task A_call_keeps_its_request_and_its_response()
    {
        var store = Store();
        var request = "{ \"name\" : \"Zoë 🚚\" }" + new string('x', 100_000);
        await store.AddAsync(New("call", request), _endpoint);

        var started = (await store.StartNextAsync(_endpoint))!;
        var settled = await store.SettleAsync(started, CallResult.Accepted("order 7 €"), _endpoint);

        Assert.Equal(request, started.Request);
        Assert.Equal((PacedCallStatus.Done, PacedCallOutcome.Accepted, "order 7 €"), (settled!.Status, settled.Outcome, settled.Response));
        Assert.Equal(settled, await store.FindAsync("call"));
    }

    [SkippableFact]
    public async Task Hosts_together_never_exceed_the_limit_and_send_every_call_once()
    {
        const int calls = 40;
        await AddAsync(calls);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var underWay = 0;
        var peak = 0;
        var sent = new ConcurrentBag<string>();
        var limitReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await Task.WhenAll(Stores(8).Select(store => Task.Run(async () =>
        {
            while (sent.Count < calls)
            {
                if (await store.StartNextAsync(_endpoint, timeout.Token) is not { } call)
                {
                    await Task.Delay(5);
                    continue;
                }
                lock (sent) peak = Math.Max(peak, ++underWay);
                // The first calls wait for each other, so they overlap on a slow machine too.
                if (peak >= 3) limitReached.TrySetResult();
                await limitReached.Task.WaitAsync(timeout.Token);
                await Task.Delay(50);
                lock (sent) underWay--;
                sent.Add(call.Id);
                Assert.NotNull(await store.SettleAsync(call, Accepted, _endpoint));
            }
        })));

        Assert.Equal(3, peak);
        Assert.Equal(calls, sent.Distinct().Count());
        Assert.Equal(calls, sent.Count);
    }

    [SkippableFact]
    public async Task Hosts_together_keep_the_minimum_interval_between_calls()
    {
        var endpoint = _endpoint with { MaxParallelCalls = 100, MinInterval = TimeSpan.FromMilliseconds(60) };
        await AddAsync(10, endpoint);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var started = new ConcurrentBag<PacedCall>();

        await Task.WhenAll(Stores(4).Select(store => Task.Run(async () =>
        {
            while (started.Count < 10)
                if (await store.StartNextAsync(endpoint, timeout.Token) is { } call) started.Add(call);
        })));

        // Every place is held equally long, so the differences between the ends are those between the starts.
        var ends = started.Select(call => call.SlotUntil!.Value).Order().ToArray();
        Assert.All(ends.Zip(ends.Skip(1)), pair => Assert.True(pair.Second - pair.First >= endpoint.MinInterval));
    }

    [SkippableFact]
    public async Task During_an_outage_one_test_call_at_a_time_goes_out_until_the_endpoint_answers()
    {
        var endpoint = _endpoint with { TestDelay = new(TimeSpan.FromMilliseconds(300), 1, TimeSpan.FromMilliseconds(300)) };
        await AddAsync(5);
        var hosts = Stores(2);
        for (var i = 0; i < 3; i++) await hosts[0].SettleAsync((await hosts[0].StartNextAsync(endpoint))!, Unavailable, endpoint);
        Assert.Null(await hosts[1].StartNextAsync(endpoint));

        await Task.Delay(400);
        var test = (await hosts[1].StartNextAsync(endpoint))!;
        Assert.True(test.IsTest);
        Assert.Null(await hosts[0].StartNextAsync(endpoint));

        await hosts[1].SettleAsync(test, Accepted, endpoint);
        Assert.False((await hosts[0].StartNextAsync(endpoint))!.IsTest);
        Assert.Null(await hosts[1].StartNextAsync(endpoint));
    }

    [SkippableFact]
    public async Task During_an_outage_one_host_at_a_time_gets_to_do_the_health_check()
    {
        var delay = TimeSpan.FromMilliseconds(300);
        var endpoint = _endpoint with { HasHealthCheck = true, TestDelay = new(delay, 1, delay) };
        await AddAsync(5);
        var hosts = Stores(8);
        for (var i = 0; i < 3; i++) await hosts[0].SettleAsync((await hosts[0].StartNextAsync(endpoint))!, Unavailable, endpoint);
        Assert.Null(await hosts[0].StartHealthCheckAsync(endpoint));

        await Task.Delay(delay * 1.5);
        var turn = Assert.Single(await Task.WhenAll(hosts.Select(host => host.StartHealthCheckAsync(endpoint))), turn => turn is not null)!.Value;
        Assert.Null(await hosts[1].StartNextAsync(endpoint));

        // The result of a host that lost its turn changes nothing.
        await hosts[1].SettleHealthCheckAsync(endpoint, turn - TimeSpan.FromSeconds(1), isUp: true);
        Assert.Null(await hosts[1].StartNextAsync(endpoint));

        await hosts[0].SettleHealthCheckAsync(endpoint, turn, isUp: true);
        Assert.False((await hosts[1].StartNextAsync(endpoint))!.IsTest);
        Assert.Null(await hosts[1].StartNextAsync(endpoint));
    }

    [SkippableFact]
    public async Task Calls_go_out_in_the_order_they_are_due()
    {
        var store = Store();
        foreach (var id in new[] { "c", "a", "b" })
        {
            await store.AddAsync(New(id), _endpoint);
            await Task.Delay(5);
        }

        var order = new List<string>();
        while (await store.StartNextAsync(_endpoint) is { } call) order.Add(call.Id);

        Assert.Equal(["c", "a", "b"], order);
    }

    [SkippableTheory]
    [InlineData(true, PacedCallStatus.Waiting)]
    [InlineData(false, PacedCallStatus.Done)]
    public async Task The_place_of_a_stopped_host_is_freed_once_its_time_is_over(bool recognizesRepeats, PacedCallStatus status)
    {
        var endpoint = _endpoint with { MaxParallelCalls = 1, RecognizesRepeats = recognizesRepeats };
        await AddAsync(2);
        var stopped = Store();
        var other = Store();
        var lost = (await stopped.StartNextAsync(endpoint))!;
        Assert.Equal(0, await other.CleanUpAsync(endpoint));
        Assert.Null(await other.StartNextAsync(endpoint));

        await EndPlaceAsync(lost);

        Assert.Equal(1, await other.CleanUpAsync(endpoint));
        var call = (await other.FindAsync(lost.Id))!;
        Assert.Equal((status, true), (call.Status, call.MayHaveArrived || call.Outcome == PacedCallOutcome.Unknown));
        Assert.NotNull(await other.StartNextAsync(endpoint));
    }

    [SkippableFact]
    public async Task A_result_of_an_attempt_that_was_repeated_changes_nothing()
    {
        var endpoint = _endpoint with { MaxParallelCalls = 1, RecognizesRepeats = true };
        await AddAsync(1);
        var store = Store();
        var first = (await store.StartNextAsync(endpoint))!;
        await EndPlaceAsync(first);
        await store.CleanUpAsync(endpoint);
        var second = (await store.StartNextAsync(endpoint))!;

        Assert.Null(await store.SettleAsync(first, CallResult.Rejected("late"), endpoint));
        Assert.Equal(second, await store.FindAsync(first.Id));
    }

    [SkippableFact]
    public async Task A_call_that_waited_too_long_is_not_sent_but_given_up()
    {
        await AddAsync(1, _endpoint with { MaxAge = TimeSpan.Zero });
        var store = Store();

        Assert.Null(await store.StartNextAsync(_endpoint));
        Assert.Equal(1, await store.ExpireAsync());
        Assert.Equal(PacedCallOutcome.GaveUp, (await store.FindAsync("call-0"))!.Outcome);
        Assert.Equal(0, await store.ExpireAsync());
    }

    [SkippableFact]
    public async Task A_call_under_way_does_not_expire_before_its_host_must_have_stopped()
    {
        var store = Store();
        await AddAsync(1, _endpoint with { MaxAge = TimeSpan.FromSeconds(1) });
        var started = (await store.StartNextAsync(_endpoint))!;
        await Task.Delay(TimeSpan.FromSeconds(1.1));
        Assert.Equal(0, await store.ExpireAsync());

        await EndPlaceAsync(started);

        Assert.Equal(1, await store.ExpireAsync());
        Assert.Equal(PacedCallOutcome.Unknown, (await store.FindAsync(started.Id))!.Outcome);
    }

    [SkippableFact]
    public async Task A_call_that_may_have_arrived_is_not_sent_again_once_the_endpoint_no_longer_recognizes_repeats()
    {
        var store = Store();
        await AddAsync(1);
        var recognizing = _endpoint with { RecognizesRepeats = true };
        await store.SettleAsync((await store.StartNextAsync(recognizing))!, CallResult.Unknown("timed out"), recognizing);

        Assert.Null(await store.StartNextAsync(_endpoint));
        Assert.Equal(1, await store.CleanUpAsync(_endpoint));
        Assert.Equal(PacedCallOutcome.Unknown, (await store.FindAsync("call-0"))!.Outcome);
    }

    [SkippableFact]
    public async Task A_finished_call_is_taken_by_one_host_at_a_time_until_it_is_removed()
    {
        await AddAsync(2);
        var hosts = Stores(4);
        var settled = (await hosts[0].SettleAsync((await hosts[0].StartNextAsync(_endpoint))!, Accepted, _endpoint))!;
        Assert.Empty(await hosts[1].TakeFinishedAsync(10));

        await Task.Delay(PacedCall.HandBackInterval + TimeSpan.FromMilliseconds(100));
        var taken = (await Task.WhenAll(hosts.Select(host => host.TakeFinishedAsync(10)))).SelectMany(calls => calls);
        Assert.Equal([settled], taken);

        await Task.Delay(PacedCall.HandBackInterval + TimeSpan.FromMilliseconds(100));
        Assert.Equal(settled.Id, Assert.Single(await hosts[1].TakeFinishedAsync(10)).Id);

        await hosts[1].RemoveAsync(settled);
        Assert.Null(await hosts[0].FindAsync(settled.Id));
        Assert.NotNull(await hosts[0].StartNextAsync(_endpoint));
    }

    [SkippableFact]
    public async Task Removing_leaves_a_call_alone_that_changed_in_the_meantime()
    {
        await AddAsync(1);
        var store = Store();
        var started = (await store.StartNextAsync(_endpoint))!;
        await store.SettleAsync(started, Accepted, _endpoint);

        await store.RemoveAsync(started);

        Assert.NotNull(await store.FindAsync(started.Id));
    }

    [SkippableFact]
    public async Task Tenants_have_their_own_calls_and_limits()
    {
        var endpoint = _endpoint with { MaxParallelCalls = 1 };
        var (one, other) = (Store("tenant-a"), Store("Tenant-A"));
        Assert.True(await one.AddAsync(New("call", "1"), endpoint));
        Assert.Null(await other.FindAsync("call"));
        Assert.True(await other.AddAsync(New("call", "2"), endpoint));

        Assert.Equal("1", (await one.StartNextAsync(endpoint))!.Request);
        Assert.Equal("2", (await other.StartNextAsync(endpoint))!.Request);
    }

    private static NewPacedCall New(string id, string request = "{}") => new(id, "run", $"wait-{id}", request);

    private async Task AddAsync(int calls, PacedEndpoint? endpoint = null)
    {
        var store = Store();
        for (var i = 0; i < calls; i++) await store.AddAsync(New($"call-{i}"), endpoint ?? _endpoint);
    }

    private async Task EndPlaceAsync(PacedCall call)
    {
        await using var scope = Host().CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<PacedCallsDbContext>().Calls.Where(row => row.Endpoint == call.Endpoint && row.Id == call.Id)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.SlotUntil, call.CreatedAt));
    }

    private IPacedCallStore[] Stores(int count) => Enumerable.Range(0, count).Select(_ => Store()).ToArray();

    // Tests share a database, so each one is a tenant of its own.
    private IPacedCallStore Store(string tenant = "tenant") =>
        Host($"{tenant}-{_endpoint.Name}").CreateScope().ServiceProvider.GetRequiredService<IPacedCallStore>();

    private ServiceProvider Host(string tenant = "tenant")
    {
        Skip.If(database.SkipReason is not null, database.SkipReason);
        var host = new ServiceCollection().AddLogging().AddPersistenceCore(tenant)
            .AddPacedCallsEntityFrameworkCore(database.Provider, database.ConnectionString)
            .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        _hosts.Add(host);
        return host;
    }
}
