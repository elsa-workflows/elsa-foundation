using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Elsa.Foundation.Identity.Core.Security;
using Elsa.PacedCalls.Core;
using Xunit;

namespace Elsa.PacedCalls.Api.Tests;

public sealed class PacedCallsApiTests
{
    [Fact]
    public async Task An_operator_sees_the_endpoints_and_what_waits_for_them()
    {
        await using var host = await ApiHost.StartAsync(calls: 3);
        var started = await host.WithStoreAsync(store => store.StartNextAsync(ApiHost.Orders));

        var endpoint = Assert.Single((await host.Client().GetFromJsonAsync<JsonElement>("endpoints")).GetProperty("items").EnumerateArray());

        Assert.Equal("orders", endpoint.GetProperty("endpoint").GetString());
        Assert.Equal((2, 1), (endpoint.GetProperty("waiting").GetInt32(), endpoint.GetProperty("underWay").GetInt32()));
        Assert.Equal(started!.CreatedAt, endpoint.GetProperty("oldestAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task Waiting_calls_come_in_pages_without_what_they_send()
    {
        await using var host = await ApiHost.StartAsync(calls: 5);
        var client = host.Client();
        var ids = new List<string?>();
        var pages = 0;

        for (string? next = "endpoints/orders/waiting-calls?count=2"; next is not null; pages++)
        {
            var text = await client.GetStringAsync(next);
            Assert.DoesNotContain("in the request", text);
            var page = JsonSerializer.Deserialize<JsonElement>(text);
            ids.AddRange(page.GetProperty("items").EnumerateArray().Select(call => call.GetProperty("id").GetString()));
            next = page.TryGetProperty("next", out var after) && after.GetString() is { } value
                ? $"endpoints/orders/waiting-calls?count=2&after={Uri.EscapeDataString(value)}" : null;
        }

        Assert.Equal(["call-0", "call-1", "call-2", "call-3", "call-4"], ids);
        Assert.Equal(3, pages);
    }

    [Theory]
    [InlineData("count=0")]
    [InlineData("count=201")]
    [InlineData("count=many")]
    [InlineData("after=nonsense")]
    [InlineData("after=5_%00")]
    [InlineData("after=99999999999999999999_call-0")]
    [InlineData("after=9223372036854775807_call-0")]
    public async Task A_page_that_cannot_be_is_refused(string query)
    {
        await using var host = await ApiHost.StartAsync(calls: 0);

        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client().GetAsync($"endpoints/orders/waiting-calls?{query}")).StatusCode);
    }

    [Fact]
    public async Task A_paused_endpoint_gets_no_calls_until_it_is_resumed()
    {
        await using var host = await ApiHost.StartAsync(calls: 1);
        var client = host.Client();

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("endpoints/orders/pause", null)).StatusCode);
        Assert.Null(await host.WithStoreAsync(store => store.StartNextAsync(ApiHost.Orders)));

        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync("endpoints/orders/resume", null)).StatusCode);
        Assert.NotNull(await host.WithStoreAsync(store => store.StartNextAsync(ApiHost.Orders)));
    }

    [Fact]
    public async Task A_failed_call_can_be_retried_now()
    {
        await using var host = await ApiHost.StartAsync(calls: 1);
        await host.WithStoreAsync(async store => await store.SettleAsync((await store.StartNextAsync(ApiHost.Orders))!, CallResult.Unavailable("503"), ApiHost.Orders));
        Assert.Null(await host.WithStoreAsync(store => store.StartNextAsync(ApiHost.Orders)));

        Assert.Equal(HttpStatusCode.NoContent, (await host.Client().PostAsync("waiting-calls/call-0/retry", null)).StatusCode);

        Assert.NotNull(await host.WithStoreAsync(store => store.StartNextAsync(ApiHost.Orders)));
    }

    [Fact]
    public async Task A_rejected_call_ends_with_the_reason_of_the_operator()
    {
        await using var host = await ApiHost.StartAsync(calls: 1);

        Assert.Equal(HttpStatusCode.NoContent, (await host.Client().PostAsJsonAsync("waiting-calls/call-0/reject", new { reason = "Cancelled by phone." })).StatusCode);

        var call = await host.WithStoreAsync(store => store.FindAsync("call-0"));
        Assert.Equal((PacedCallOutcome.Rejected, "Cancelled by phone."), (call!.Outcome, call.Reason));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("a\0b")]
    [InlineData(null)]
    public async Task A_call_is_not_rejected_without_a_reason(string? reason)
    {
        await using var host = await ApiHost.StartAsync(calls: 1);

        Assert.Equal(HttpStatusCode.BadRequest, (await host.Client().PostAsJsonAsync("waiting-calls/call-0/reject", new { reason })).StatusCode);
        Assert.Equal(PacedCallStatus.Waiting, (await host.WithStoreAsync(store => store.FindAsync("call-0")))!.Status);
    }

    [Fact]
    public async Task What_is_not_there_or_not_waiting_cannot_be_changed()
    {
        await using var host = await ApiHost.StartAsync(calls: 1);
        await host.WithStoreAsync(store => store.StartNextAsync(ApiHost.Orders));
        var client = host.Client();

        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsync("waiting-calls/call-0/retry", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("waiting-calls/no-such-call/retry", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("endpoints/no-such-endpoint/waiting-calls")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("endpoints/no-such-endpoint/pause", null)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("endpoints/no-such-endpoint/resume", null)).StatusCode);
        Assert.Empty(host.Audit.Events);
    }

    [Fact]
    public async Task Every_change_records_who_did_it()
    {
        await using var host = await ApiHost.StartAsync(calls: 1);
        var client = host.Client();

        await client.PostAsync("endpoints/orders/pause", null);
        await client.PostAsync("endpoints/orders/resume", null);
        await client.PostAsync("waiting-calls/call-0/retry", null);
        await client.PostAsJsonAsync("waiting-calls/call-0/reject", new { reason = "no" });

        Assert.Equal([("paced-calls.pause", "orders"), ("paced-calls.resume", "orders"), ("paced-calls.retry", "call-0"), ("paced-calls.reject", "call-0")],
            host.Audit.Events.Select(change => (change.Action, change.Target)));
        Assert.All(host.Audit.Events, change => Assert.Equal((AuditEventCategory.WorkflowOperation, "operator", "tenant"), (change.Category, change.Actor, change.TenantId)));
        Assert.Equal(("run-0", "orders"), (host.Audit.Events.Last().Detail["WorkflowExecutionId"], host.Audit.Events.Last().Detail["Endpoint"]));
    }

    [Fact]
    public async Task A_change_that_fails_is_recorded_too_because_it_may_have_been_made()
    {
        await using var host = await ApiHost.StartAsync(calls: 0);
        host.LoseDatabase();

        Assert.False((await host.Client().PostAsync("endpoints/orders/pause", null)).IsSuccessStatusCode);

        var change = Assert.Single(host.Audit.Events);
        Assert.Equal(("paced-calls.pause", "orders", AuditEventOutcome.Failure), (change.Action, change.Target, change.Outcome));
    }

    [Fact]
    public async Task Who_may_change_may_also_see()
    {
        await using var host = await ApiHost.StartAsync(calls: 0);

        Assert.Equal(HttpStatusCode.OK, (await host.Client("paced-calls:manage").GetAsync("endpoints")).StatusCode);
    }

    [Theory]
    [InlineData("GET", "endpoints", "other:read")]
    [InlineData("GET", "endpoints/orders/waiting-calls", "other:read")]
    [InlineData("POST", "endpoints/orders/pause", "paced-calls:read")]
    [InlineData("POST", "endpoints/orders/resume", "paced-calls:read")]
    [InlineData("POST", "waiting-calls/call-0/retry", "paced-calls:read")]
    [InlineData("POST", "waiting-calls/call-0/reject", "paced-calls:read")]
    public async Task A_caller_without_the_permission_is_refused(string method, string path, string permission)
    {
        await using var host = await ApiHost.StartAsync(calls: 0);
        using var request = new HttpRequestMessage(new HttpMethod(method), path);
        if (path.EndsWith("reject")) request.Content = JsonContent.Create(new { reason = "no" });

        Assert.Equal(HttpStatusCode.Forbidden, (await host.Client(permission).SendAsync(request)).StatusCode);
    }
}
