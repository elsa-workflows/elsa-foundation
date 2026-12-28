using Elsa.Workflows.Engine.Serving;
using System.Text.Json;
using Elsa.Workflows.Engine.Testing;
using Elsa.Workflows.Runtime.Api;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Core;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed class EngineParkRecoveryTests
{
    [Theory]
    [InlineData("""{"mode":"Retry","retryToken":"mark"}""", RecoverMode.Retry)]
    [InlineData("""{"mode":"Resume","token":"mark"}""", RecoverMode.Resume)]
    [InlineData("""{"token":"mark"}""", RecoverMode.Resume)]
    public void Recovery_preserves_explicit_intent_and_legacy_resume(string body, RecoverMode mode)
    {
        var actor = new ActorRef("owner");
        var selection = JsonSerializer.Deserialize<EngineParkRecovery.Selection>(body, JsonSerializerOptions.Web)!;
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
        Assert.Null(JsonSerializer.Deserialize<EngineParkRecovery.Selection>(body, JsonSerializerOptions.Web)!
            .ParkCommand(new ActorRef("owner")));

    [Fact]
    public async Task A_recovery_requires_provider_confirmation_for_the_bound_tenant_actor_park_and_mode()
    {
        var scope = ContractScopes.Bind("chosen");
        var actor = new ActorRef("owner");
        var ingress = new EngineOperatorIngress((_, _) => throw new InvalidOperationException(), _ => throw new InvalidOperationException());
        Assert.False(await EngineParkRecovery.CanRecoverAsync(ingress, scope, actor, "mark", RecoverMode.Retry, default));
        var enabled = ingress with
        {
            CanRecover = (bound, target, mark, mode, _) =>
                ValueTask.FromResult(bound == scope && target == actor && mark == "mark" && mode == RecoverMode.Retry)
        };
        Assert.True(await EngineParkRecovery.CanRecoverAsync(enabled, scope, actor, "mark", RecoverMode.Retry, default));
        Assert.False(await EngineParkRecovery.CanRecoverAsync(enabled, scope, actor, "mark", RecoverMode.Resume, default));
        Assert.False(await EngineParkRecovery.CanRecoverAsync(enabled, scope, actor, "stale", RecoverMode.Retry, default));
        Assert.False(await EngineParkRecovery.CanRecoverAsync(enabled, scope, new ActorRef("other"), "mark", RecoverMode.Retry, default));
        Assert.False(await EngineParkRecovery.CanRecoverAsync(enabled, ContractScopes.Bind("other"), actor, "mark", RecoverMode.Retry, default));
    }
}
