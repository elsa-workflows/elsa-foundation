using Elsa.PacedCalls.Core;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.PacedCalls.Persistence.EntityFrameworkCore.Tests;

// What an operator sees and does.
public abstract partial class PacedCallStoreTests
{
    [SkippableFact]
    public async Task The_backlog_shows_what_waits_since_when()
    {
        var other = _endpoint with { Name = $"{_endpoint.Name}-other", FailuresBeforeClosing = 1 };
        await AddAsync(3);
        var store = Store();
        await store.AddAsync(New("other"), other);
        var first = (await store.StartNextAsync(_endpoint))!;
        await store.SettleAsync((await store.StartNextAsync(other))!, Accepted, other);
        await store.AddAsync(New("other-2"), other);
        await store.SettleAsync((await store.StartNextAsync(other))!, Unavailable, other);

        var endpoints = await Backlog().GetEndpointsAsync();

        Assert.Equal([_endpoint.Name, other.Name], endpoints.Select(endpoint => endpoint.Endpoint));
        Assert.Equal(new EndpointBacklog(_endpoint.Name, null, null, 2, 1, first.CreatedAt), endpoints[0]);
        Assert.Equal((1, 0, true), (endpoints[1].Waiting, endpoints[1].UnderWay, endpoints[1].ClosedAt is not null));
        Assert.Empty(await Backlog("other-tenant").GetEndpointsAsync());
    }

    [SkippableFact]
    public async Task An_endpoint_without_calls_has_no_oldest_call()
    {
        await AddAsync(1);
        var store = Store();
        await store.SettleAsync((await store.StartNextAsync(_endpoint))!, Accepted, _endpoint);

        Assert.Equal([new EndpointBacklog(_endpoint.Name, null, null, 0, 0, null)], await Backlog().GetEndpointsAsync());
    }

    [SkippableFact]
    public async Task Waiting_calls_come_in_pages_in_the_order_they_are_due()
    {
        // The failed call must come after the others, also when the clock gives them all the same time.
        var endpoint = _endpoint with { RetryDelay = new(TimeSpan.FromMinutes(1), 1, TimeSpan.FromMinutes(1)) };
        await AddAsync(5);
        var store = Store();
        await store.SettleAsync((await store.StartNextAsync(endpoint))!, Unavailable, endpoint);
        await store.StartNextAsync(endpoint);
        var backlog = Backlog();

        var first = await backlog.GetWaitingAsync(_endpoint.Name, 2);
        var second = await backlog.GetWaitingAsync(_endpoint.Name, 3, new(first![^1].DueAt, first[^1].Id));

        Assert.Equal(["call-2", "call-3", "call-4", "call-0"], first.Concat(second!).Select(call => call.Id));
        Assert.Empty((await backlog.GetWaitingAsync(_endpoint.Name, 3, new(second![^1].DueAt, second[^1].Id)))!);
        Assert.Null(await backlog.GetWaitingAsync("no-such-endpoint", 3));
        var failed = second[^1];
        Assert.Equal((1, "503", "run", false), (failed.Attempts, failed.Reason, failed.RunId, failed.MayHaveArrived));
    }

    [SkippableFact]
    public async Task A_paused_endpoint_gets_no_calls_and_no_health_checks_until_it_is_resumed()
    {
        var endpoint = _endpoint with { HasHealthCheck = true, FailuresBeforeClosing = 1, TestDelay = new(TimeSpan.Zero, 1, TimeSpan.Zero) };
        await AddAsync(3, endpoint);
        var store = Store();
        var backlog = Backlog();
        var underWay = (await store.StartNextAsync(endpoint))!;

        Assert.True(await backlog.PauseAsync(endpoint.Name));
        Assert.Null(await store.StartNextAsync(endpoint));
        Assert.NotNull(Assert.Single(await backlog.GetEndpointsAsync()).PausedAt);
        await store.SettleAsync(underWay, Unavailable, endpoint);
        Assert.Null(await store.StartHealthCheckAsync(endpoint));

        Assert.True(await backlog.ResumeAsync(endpoint.Name));
        await store.SettleHealthCheckAsync(endpoint, (await store.StartHealthCheckAsync(endpoint))!.Value, isUp: true);
        Assert.NotNull(await store.StartNextAsync(endpoint));
    }

    [SkippableFact]
    public async Task Pausing_twice_keeps_the_first_moment()
    {
        await AddAsync(1);
        var backlog = Backlog();
        await backlog.PauseAsync(_endpoint.Name);
        var since = (await backlog.GetEndpointsAsync())[0].PausedAt;

        await backlog.PauseAsync(_endpoint.Name);

        Assert.Equal(since, (await backlog.GetEndpointsAsync())[0].PausedAt);
        Assert.False(await backlog.PauseAsync("no-such-endpoint"));
        Assert.False(await backlog.ResumeAsync("no-such-endpoint"));
    }

    [SkippableFact]
    public async Task A_waiting_call_can_be_retried_now_with_all_its_attempts()
    {
        var endpoint = _endpoint with { MaxAttempts = 2, RetryDelay = new(TimeSpan.FromHours(1), 1, TimeSpan.FromHours(1)) };
        await AddAsync(1, endpoint);
        var store = Store();
        var failed = await store.SettleAsync((await store.StartNextAsync(endpoint))!, Unavailable, endpoint);
        Assert.Null(await store.StartNextAsync(endpoint));

        Assert.Equal(CallChangeStatus.Changed, (await Backlog().RetryNowAsync(failed!.Id)).Status);

        var again = (await store.StartNextAsync(endpoint))!;
        Assert.Equal(PacedCallStatus.Waiting, (await store.SettleAsync(again, Unavailable, endpoint))!.Status);
    }

    [SkippableFact]
    public async Task A_call_that_is_due_already_keeps_its_place_when_it_is_retried()
    {
        await AddAsync(3);

        await Backlog().RetryNowAsync("call-0");

        Assert.Equal("call-0", (await Store().StartNextAsync(_endpoint))!.Id);
    }

    [SkippableFact]
    public async Task A_waiting_call_can_be_rejected_and_its_workflow_hears_why()
    {
        await AddAsync(1);

        var change = await Backlog().RejectAsync("call-0", "The order was cancelled by phone.");

        Assert.Equal((CallChangeStatus.Changed, "run", (string?)null), (change.Status, change.Call?.RunId, change.Call?.Reason));

        Assert.Null(await Store().StartNextAsync(_endpoint));
        var call = (await Store().FindAsync("call-0"))!;
        Assert.Equal((PacedCallStatus.Done, PacedCallOutcome.Rejected, "The order was cancelled by phone."), (call.Status, call.Outcome, call.Reason));
    }

    [SkippableFact]
    public async Task Only_a_waiting_call_can_be_changed()
    {
        await AddAsync(1);
        await Store().StartNextAsync(_endpoint);
        var backlog = Backlog();

        Assert.Equal(CallChangeStatus.NotWaiting, (await backlog.RetryNowAsync("call-0")).Status);
        Assert.Equal(CallChangeStatus.NotWaiting, (await backlog.RejectAsync("call-0", "no")).Status);
        Assert.Equal(CallChangeStatus.NotFound, (await backlog.RetryNowAsync("no-such-call")).Status);
        Assert.Equal(CallChangeStatus.NotFound, (await Backlog("other-tenant").RejectAsync("call-0", "no")).Status);
    }

    private IPacedCallBacklog Backlog(string tenant = "tenant") =>
        Host($"{tenant}-{_endpoint.Name}").CreateScope().ServiceProvider.GetRequiredService<IPacedCallBacklog>();
}
