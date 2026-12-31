using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Prompts;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.AI.Tests.Prompts;

public sealed class AssistantPromptDeliveryTests
{
    [Fact]
    public async Task An_identity_without_a_fingerprint_is_refused_before_anything_is_recorded()
    {
        await using var provider = AssistantTestServices.Create();
        var sessions = provider.GetRequiredService<IAssistantSessionService>();
        var session = await sessions.CreateAsync(new("tenant-1", "actor-1", "conversation-1",
            DeterministicAssistantProvider.Id, "explain", null, AssistantPolicy.Default, new Dictionary<string, string>()));
        await using var scope = provider.CreateAsyncScope();
        var prompts = scope.ServiceProvider.GetRequiredService<AssistantPromptDelivery>();

        await Assert.ThrowsAsync<ArgumentException>(() => prompts.DeliverAsync(session, new("First") { RequestId = "r-1" }));

        Assert.Empty(await sessions.ListMessagesAsync(session.Id));
    }
}
