using System.Text.Json;
using Elsa.Activities;
using Elsa.Activities.Testing;
using Elsa.PacedCalls.Core;
using Elsa.Serialization.Core;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.PacedCalls.Tests;

public sealed class SendPacedCallTests
{
    private static readonly ActivityExecutionContext Context = new("run", "submit", "0", 1, "submit-0");

    [Theory]
    [InlineData(PacedCallOutcome.Accepted)]
    [InlineData(PacedCallOutcome.Rejected)]
    [InlineData(PacedCallOutcome.GaveUp)]
    [InlineData(PacedCallOutcome.Unknown)]
    public Task A_call_ends_with_the_outcome_that_comes_back(PacedCallOutcome outcome) => Check(async run =>
    {
        var handOver = Assert.IsType<Wait.Job>(Assert.Single((await run.ExecuteAsync(Context)).Waits!));
        Assert.True(handOver.OpensTrackedWait);
        var id = handOver.Arguments!.Value.GetProperty("id").GetString();

        var waiting = await run.ResumeAsync(Context, Payload(HandOverResult.Done));
        Assert.Equal($"paced-call:{id}", Assert.IsType<Wait.Event>(Assert.Single(waiting.Waits!)).Key);

        var done = await run.ResumeAsync(Context, Payload(new PacedCallResult(outcome, "order 7", null, 2, false)));
        Assert.Equal((ActivityTransitionKind.Complete, outcome.ToString()), (done.Kind, done.Outcome));
        Assert.Equal("order 7", Assert.IsType<JsonElement>(done.Result).GetProperty("response").GetString());
    });

    [Fact]
    public Task The_same_call_is_handed_over_again_when_it_could_not_be_stored() => Check(async run =>
    {
        var first = Assert.IsType<Wait.Job>(Assert.Single((await run.ExecuteAsync(Context)).Waits!));

        var second = Assert.IsType<Wait.Job>(Assert.Single((await run.ResumeAsync(Context, Payload(HandOverResult.TryAgain))).Waits!));

        Assert.True(second.OpensTrackedWait);
        Assert.Equal(first.Arguments!.Value.GetRawText(), second.Arguments!.Value.GetRawText());
    });

    [Fact]
    public Task A_refused_call_is_a_fault() => Check(async run =>
    {
        await run.ExecuteAsync(Context);

        Assert.Equal("paced-call.not-handed-over", (await run.ResumeAsync(Context, Payload(HandOverResult.Refused))).Fault?.Code);
    });

    [Fact]
    public Task An_endpoint_that_the_host_does_not_have_is_a_fault() => Check(async run =>
        Assert.Equal("paced-call.unknown-endpoint", (await run.ExecuteAsync(Context)).Fault?.Code), endpoint: "invoices");

    private static async Task Check(Func<ActivityScenarioRun<SendPacedCall>, Task> scenario, string endpoint = "orders")
    {
        var services = new ServiceCollection();
        services.AddPacedEndpoint<NoHandler>(new() { Name = "orders" });
        new PacedCallsFeature().ConfigureServices(services);
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var registration = Assert.Single(scope.ServiceProvider.GetRequiredService<IActivityRegistry>().All);
        await ActivityConformance.Check(new ActivityScenario<SendPacedCall>(
            () => Assert.IsType<SendPacedCall>(registration.Create(scope.ServiceProvider)), scenario, (activity, _) => activity.Endpoint = endpoint));
    }

    private static JsonElement Payload<T>(T value) => JsonSerializer.SerializeToElement(value, JsonBaseline.Options);

    private sealed class NoHandler : IPacedCallHandler
    {
        public Task<CallResult> SendAsync(PacedCall call, CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
