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
public abstract class PacedCallStoreTests(IPacedCallDatabase database) : IAsyncLifetime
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
        var added = await Task.WhenAll(Stores(8).Select(store => store.AddAsync("same", _endpoint, "{}")));

        Assert.Single(added, isNew => isNew);
    }

    [SkippableFact]
    public async Task A_call_keeps_its_request_and_its_response()
    {
        var store = Store();
        var request = "{ \"name\" : \"Zoë 🚚\" }" + new string('x', 100_000);
        await store.AddAsync("call", _endpoint, request);

        var started = (await store.StartNextAsync(_endpoint))!;
        Assert.True(await store.SettleAsync(started, CallResult.Accepted("order 7 €"), _endpoint));

        Assert.Equal(request, started.Request);
        Assert.Equal(started with { Status = PacedCallStatus.Done, Outcome = PacedCallOutcome.Accepted, Response = "order 7 €", SlotUntil = null },
            await store.FindAsync("call"));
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
                await Task.Delay(50);
                lock (sent) underWay--;
                sent.Add(call.Id);
                Assert.True(await store.SettleAsync(call, Accepted, _endpoint));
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
    public async Task Calls_go_out_in_the_order_they_are_due()
    {
        var store = Store();
        foreach (var id in new[] { "c", "a", "b" })
        {
            await store.AddAsync(id, _endpoint, "{}");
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

        Assert.False(await store.SettleAsync(first, CallResult.Rejected("late"), endpoint));
        Assert.Equal(second, await store.FindAsync(first.Id));
    }

    [SkippableFact]
    public async Task A_call_that_waited_too_long_is_not_sent_but_given_up()
    {
        var endpoint = _endpoint with { MaxAge = TimeSpan.Zero };
        await AddAsync(1);
        var store = Store();

        Assert.Null(await store.StartNextAsync(endpoint));
        Assert.Equal(1, await store.CleanUpAsync(endpoint));
        Assert.Equal(PacedCallOutcome.GaveUp, (await store.FindAsync("call-0"))!.Outcome);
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
    public async Task Tenants_have_their_own_calls_and_limits()
    {
        var endpoint = _endpoint with { MaxParallelCalls = 1 };
        var (one, other) = (Store("tenant-a"), Store("Tenant-A"));
        Assert.True(await one.AddAsync("call", endpoint, "1"));
        Assert.Null(await other.FindAsync("call"));
        Assert.True(await other.AddAsync("call", endpoint, "2"));

        Assert.Equal("1", (await one.StartNextAsync(endpoint))!.Request);
        Assert.Equal("2", (await other.StartNextAsync(endpoint))!.Request);
    }

    private async Task AddAsync(int calls, PacedEndpoint? endpoint = null)
    {
        var store = Store();
        for (var i = 0; i < calls; i++) await store.AddAsync($"call-{i}", endpoint ?? _endpoint, "{}");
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
