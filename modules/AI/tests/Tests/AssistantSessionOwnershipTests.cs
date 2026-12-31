using System.Security.Claims;
using System.Text.Json;
using Elsa.AI.Api;
using Elsa.Api.AspNetCore;
using Elsa.Testing;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Turns;
using Elsa.AI.Core.Storage;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.AI.Tests;

/// <summary>
/// #3441 T014 (FR-017, research R5): two host processes over one record store. At most one owns a session's work; a
/// live lease elsewhere is a retryable refusal, a superseded owner's writes are refused, and its row and turn end.
/// </summary>
public sealed class AssistantSessionOwnershipTests
{
    private static readonly TimeSpan HandoffTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PastLease = InMemoryAssistantSessionRecordStore.LeaseDuration + TimeSpan.FromSeconds(1);

    [Fact]
    public async Task A_live_lease_elsewhere_is_refused_with_a_retry_hint_and_every_guarded_write_extends_it()
    {
        using var harness = new AssistantRestartHarness();
        var a = harness.Host;
        var session = await a.CreateAsync();
        var created = (await harness.Store.LoadAsync(session.Id))!;
        using var b = harness.StartAnotherHost();

        var refused = await Assert.ThrowsAsync<AssistantSessionOwnershipException>(() => b.Sessions.FindAsync(session.Id));
        Assert.Equal(AssistantSessionOwnershipException.OwnedElsewhere, refused.Code);
        Assert.Equal(created.LeaseExpiresAt, refused.RetryAt);
        Assert.Equal((created.Owner, created.Version), ((await harness.Store.LoadAsync(session.Id))!.Owner, (await harness.Store.LoadAsync(session.Id))!.Version));

        // Each write by the owner extends its lease, so another process stays refused past the first lease.
        harness.Clock.Advance(TimeSpan.FromSeconds(20));
        await a.PostAsync(session, "hello");
        harness.Clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(AssistantSessionOwnershipException.OwnedElsewhere,
            (await Assert.ThrowsAsync<AssistantSessionOwnershipException>(() => b.Sessions.FindAsync(session.Id))).Code);

        // A lapsed lease is taken over with a new fence, and the earlier owner's next write is refused.
        harness.Clock.Advance(PastLease);
        Assert.Equal(session.Id, (await b.Sessions.FindAsync(session.Id))!.Id);
        Assert.Equal(created.Owner!.Fence + 1, (await harness.Store.LoadAsync(session.Id))!.Owner!.Fence);
        Assert.Equal(AssistantSessionOwnershipException.OwnershipLost,
            (await Assert.ThrowsAsync<AssistantSessionOwnershipException>(() => a.Sessions.AddContextAsync(session.Id,
                [new("attachment-1", "test", null, "Label", "test.kind", AssistantContextSensitivity.Internal, "scope", "Summary", null, new Dictionary<string, string>())]))).Code);
        Assert.Empty(await b.Sessions.ListContextAsync(session.Id));
        Assert.Single(await b.Sessions.ListMessagesAsync(session.Id));
    }

    [Fact]
    public async Task Losing_ownership_mid_call_evicts_the_row_and_cancels_the_running_turn()
    {
        using var harness = new AssistantRestartHarness();
        var a = harness.Host;
        var session = await a.CreateAsync();
        await a.PostAsync(session, "hello");
        var held = harness.Provider.HoldNext();
        var running = Task.Run(() => a.StreamAsync(session));
        await held.Entered.Task.WaitAsync(HandoffTimeout);
        harness.Clock.Advance(PastLease);
        using var b = harness.StartAnotherHost();
        Assert.NotNull(await b.Sessions.FindAsync(session.Id));

        var lost = await Assert.ThrowsAsync<AssistantSessionOwnershipException>(() => a.Sessions.AddContextAsync(session.Id,
            [new("attachment-1", "test", null, "Label", "test.kind", AssistantContextSensitivity.Internal, "scope", "Summary", null, new Dictionary<string, string>())]));

        Assert.Equal(AssistantSessionOwnershipException.OwnershipLost, lost.Code);
        // The running turn was cancelled through the registry; it ends without the provider being released.
        var ended = await Assert.ThrowsAnyAsync<Exception>(() => running.WaitAsync(HandoffTimeout));
        Assert.NotNull(AssistantSessionOwnershipException.Find(ended));
        Assert.False(a.Services.GetRequiredService<IAssistantTurnRegistry>().IsActive(session.Id));
        // The row was evicted: the earlier owner now sees the live lease elsewhere instead of its stale copy.
        Assert.Equal(AssistantSessionOwnershipException.OwnedElsewhere,
            (await Assert.ThrowsAsync<AssistantSessionOwnershipException>(() => a.Sessions.FindAsync(session.Id))).Code);
        var interrupted = Assert.Single(await b.Sessions.ListMessagesAsync(session.Id));
        Assert.Equal(AssistantMessageStatusReasons.Interrupted, interrupted.StatusReason);
        held.Release.TrySetResult();
    }

    [Fact]
    public async Task The_lease_is_renewed_in_the_background_only_while_a_turn_runs_or_an_execution_is_dispatched()
    {
        using var harness = new AssistantRestartHarness();
        var a = harness.Host;
        var session = await a.CreateAsync();
        using var b = harness.StartAnotherHost();
        await a.PostAsync(session, "hello");
        Assert.False(a.Owner.RenewalActive);
        var held = harness.Provider.HoldNext();
        var running = Task.Run(() => a.StreamAsync(session));
        await held.Entered.Task.WaitAsync(HandoffTimeout);
        Assert.True(a.Owner.RenewalActive);

        harness.Clock.Advance(TimeSpan.FromSeconds(20));
        await a.Owner.RenewLeasesAsync();
        harness.Clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Equal(AssistantSessionOwnershipException.OwnedElsewhere,
            (await Assert.ThrowsAsync<AssistantSessionOwnershipException>(() => b.Sessions.FindAsync(session.Id))).Code);
        held.Release.SetResult();
        Assert.Equal(AssistantStreamEventKind.Completed, (await running.WaitAsync(HandoffTimeout))[^1].Kind);

        // An idle session is not renewed: once its last write's lease lapses, another process may take it over.
        await a.Owner.RenewLeasesAsync();
        harness.Clock.Advance(PastLease);
        await a.Owner.RenewLeasesAsync();
        Assert.NotNull(await b.Sessions.FindAsync(session.Id));
    }

    [Fact]
    public async Task A_dispatched_execution_keeps_its_lease_alive()
    {
        using var harness = new AssistantRestartHarness();
        var a = harness.Host;
        var session = await a.CreateAsync();
        var proposal = (await a.Invoker.DispatchAsync(AssistantRecoveryRestartTests.Call(session), session.Policy)).Proposal!;
        Assert.True((await a.Proposals.ApproveAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Succeeded);
        var held = harness.Module.HoldNextDispatch();
        var execution = Task.Run(() => a.Proposals.ExecuteAsync(proposal.Id, session.ActorId, proposal.BaseRevision));
        await held.Started.Task.WaitAsync(HandoffTimeout);
        using var b = harness.StartAnotherHost();

        harness.Clock.Advance(TimeSpan.FromSeconds(20));
        await a.Owner.RenewLeasesAsync();
        harness.Clock.Advance(TimeSpan.FromSeconds(20));

        Assert.Equal(AssistantSessionOwnershipException.OwnedElsewhere,
            (await Assert.ThrowsAsync<AssistantSessionOwnershipException>(() => b.Proposals.FindAsync(proposal.Id))).Code);
        held.Release.SetResult();
        Assert.True((await execution.WaitAsync(HandoffTimeout)).Value!.Executed);
        Assert.Equal(1, harness.Module.Effects);
    }

    [Theory]
    [InlineData("GetSession")]
    [InlineData("StreamSession")]
    public async Task The_api_answers_a_session_owned_elsewhere_with_a_retryable_409(string operation)
    {
        using var harness = new AssistantRestartHarness(configure: services => services.AddRouting().AddAssistantEndpoints());
        var session = await harness.Host.CreateAsync();
        harness.Clock.Advance(TimeSpan.FromSeconds(10));
        using var b = harness.StartAnotherHost();

        var (status, retryAfter, body) = await SendAsync(b, operation, session);

        Assert.Equal(409, status);
        Assert.Equal("20", retryAfter);
        Assert.Equal(AssistantSessionOwnershipException.OwnedElsewhere, body.GetProperty("error").GetProperty("code").GetString());
    }

    private static async Task<(int Status, string? RetryAfter, JsonElement Body)> SendAsync(RecoveryHost host, string operation, AssistantSession session)
    {
        var app = new TestEndpointRouteBuilder(host.Services);
        AssistantApi.MapAssistantApi(app);
        var endpoint = Assert.Single(app.DataSources.SelectMany(source => source.Endpoints), item =>
            item.Metadata.GetMetadata<EndpointNameMetadata>()?.EndpointName == $"ElsaAIApiEndpoints{operation}");
        var context = new DefaultHttpContext
        {
            RequestServices = host.Services,
            User = new ClaimsPrincipal(new ClaimsIdentity([
                new Claim(ClaimTypes.NameIdentifier, session.ActorId), new Claim("elsa.identity.tenant_id", session.TenantId)], "test"))
        };
        context.Request.RouteValues["sessionId"] = session.Id;
        context.Response.Body = new MemoryStream();
        await endpoint.RequestDelegate!(context);
        context.Response.Body.Position = 0;
        using var response = await JsonDocument.ParseAsync(context.Response.Body);
        return (context.Response.StatusCode, context.Response.Headers.RetryAfter.ToString(), response.RootElement.Clone());
    }
}
