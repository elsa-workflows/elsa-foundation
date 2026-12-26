using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using Elsa.Workflows.Engine.TestSupport;
using Elsa.Workflows.Runtime.Api;
using Elsa.Workflows.Engine.Contracts;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class KernelParkRecoveryTests
{
    [Theory]
    [InlineData("""{"mode":"Retry","retryToken":"mark"}""", RecoverMode.Retry)]
    [InlineData("""{"mode":"Resume","token":"mark"}""", RecoverMode.Resume)]
    [InlineData("""{"token":"mark"}""", RecoverMode.Resume)]
    public void Recovery_preserves_explicit_intent_and_legacy_resume(string body, RecoverMode mode)
    {
        var actor = new ActorRef("owner");
        var selection = JsonSerializer.Deserialize<KernelParkRecovery.Selection>(body, JsonSerializerOptions.Web)!;
        Assert.Equal(new OperatorCommand("mark", mode, ExpectedTarget: actor), selection.ParkCommand(actor));
        if (mode == RecoverMode.Retry)
            Assert.Null(selection.Token);
    }

    [Theory]
    [InlineData("""{"mode":"RetryAll","token":"mark"}""")]
    [InlineData("""{"mode":"Retry","token":"mark"}""")]
    [InlineData("""{"mode":"Retry","retryToken":"mark","token":"mark"}""")]
    [InlineData("""{"mode":"Retry","retryToken":""}""")]
    [InlineData("""{"mode":"Retry","retryToken":"mark","operationId":"bulk"}""")]
    [InlineData("""{"mode":"Resume","token":"mark","reason":"bulk"}""")]
    [InlineData("""{"mode":"Resume","retryToken":"mark"}""")]
    [InlineData("""{"retryToken":"mark"}""")]
    public void Mixed_or_unrecognized_actions_cannot_recover_a_park(string body) =>
        Assert.Null(JsonSerializer.Deserialize<KernelParkRecovery.Selection>(body, JsonSerializerOptions.Web)!
            .ParkCommand(new ActorRef("owner")));

    [Fact]
    public async Task Retry_requires_provider_confirmation_for_the_bound_tenant_actor_and_park()
    {
        var scope = ContractScopes.Bind("chosen");
        var actor = new ActorRef("owner");
        var ingress = new KernelOperatorIngress((_, _) => throw new InvalidOperationException(), _ => throw new InvalidOperationException());
        Assert.False(await KernelParkRecovery.CanRetryAsync(ingress, scope, actor, "mark", default));
        var enabled = ingress with
        {
            CanRetryDelivery = (bound, target, mark, _) =>
                ValueTask.FromResult(bound == scope && target == actor && mark == "mark")
        };
        Assert.True(await KernelParkRecovery.CanRetryAsync(enabled, scope, actor, "mark", default));
        Assert.False(await KernelParkRecovery.CanRetryAsync(enabled, scope, actor, "stale", default));
        Assert.False(await KernelParkRecovery.CanRetryAsync(enabled, scope, new ActorRef("other"), "mark", default));
        Assert.False(await KernelParkRecovery.CanRetryAsync(enabled, ContractScopes.Bind("other"), actor, "mark", default));
    }
}
