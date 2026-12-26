using Elsa.AI.Core.Capabilities;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Elsa.AI.GitHubCopilot;
using Elsa.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.AI.Tests;

public sealed class AssistantFeatureRegistrationTests
{
    [Fact]
    public async Task Github_copilot_feature_registers_provider_facade()
    {
        using var provider = AssistantTestServices.Create(services => new AssistantGitHubCopilotFeature().ConfigureServices(services));
        using var scope = provider.CreateScope();
        var assistantProvider = Assert.Single(scope.ServiceProvider.GetServices<IAssistantProvider>());
        Assert.IsType<AssistantGitHubCopilotProvider>(assistantProvider);
        var diagnostics = await assistantProvider.GetDiagnosticsAsync();
        Assert.Equal(AssistantProviderKind.ProviderSdkBinding, diagnostics.Kind);
        Assert.Equal(AssistantProviderRiskProfile.ReviewRequired, diagnostics.RiskProfile);
        Assert.False(diagnostics.IsAvailable);
        Assert.Contains(AssistantProviderOperation.Chat, diagnostics.SupportedOperations);
        Assert.Contains(AssistantProviderOperation.Streaming, diagnostics.SupportedOperations);
    }

    [Fact]
    public void Workflow_assistant_feature_registers_capabilities_and_context()
    {
        using var root = AssistantTestServices.Create(services => new AssistantWorkflowsFeature().ConfigureServices(services));
        using var scope = root.CreateScope();
        var provider = scope.ServiceProvider;

        Assert.Contains(provider.GetServices<IAssistantCapabilityProvider>(), x => x.GetCapabilitiesAsync().AsTask().Result.Any(c => c.Id == "workflow.explain"));
        Assert.Contains(provider.GetServices<IAssistantContextProvider>(), x => x.ScopeKind == "workflow");
    }

    [Fact]
    public async Task Deterministic_provider_streams_contract_events_without_external_sdk()
    {
        var provider = new DeterministicAssistantProvider();
        var diagnostics = await provider.GetDiagnosticsAsync();
        var session = new AssistantSession(
            "session-1",
            "Test session",
            "tenant-1",
            "actor-1",
            "conversation-1",
            DeterministicAssistantProvider.Id,
            "explain",
            AssistantPolicy.Default,
            AssistantSessionStatus.Active,
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            null,
            new Dictionary<string, string>());

        Assert.Equal(AssistantProviderKind.ProviderSdkBinding, diagnostics.Kind);
        Assert.Equal(AssistantProviderRiskProfile.ReadOnly, diagnostics.RiskProfile);
        Assert.Contains(AssistantProviderOperation.Chat, diagnostics.SupportedOperations);

        var events = new List<AssistantStreamEvent>();
        await foreach (var item in provider.ContinueTurnAsync(AssistantTurnContext.ForMessage(session.Id, "Hello", [])))
            events.Add(item);

        // The provider yields only content; the orchestrator owns turn lifecycle (Started/StepStarted/Completed).
        var delta = Assert.Single(events);
        Assert.Equal(AssistantStreamEventKind.MessageDelta, delta.Kind);
        Assert.Equal("Deterministic assistant provider response.", delta.Content);
    }

    [Fact]
    public async Task Orchestrator_sends_latest_user_message_and_context_to_provider()
    {
        var provider = new CapturingAssistantProvider();
        var source = new AssistantTestContextSource("feature.fixture.context", "feature.fixture",
            [new("ctx-1", "feature.fixture", "resource-1", "Selected resource", "test.context", AssistantContextSensitivity.Internal,
                "selection", "Selected resource summary.", null, new Dictionary<string, string>()) { ModuleId = "feature.fixture" }]);
        using var sp = AssistantTestServices.Create(services =>
        {
            services.AddSingleton<IAssistantProvider>(provider);
            services.AddSingleton<IAssistantContextProvider>(source);
        });
        using var scope = sp.CreateScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IAssistantSessionService>();
        var streaming = scope.ServiceProvider.GetRequiredService<IAssistantStreamingService>();
        var session = await sessions.CreateAsync(new(
            "tenant-1",
            "actor-1",
            "conversation-1",
            provider.ProviderId,
            "explain",
            "Test session",
            AssistantPolicy.Default,
            new Dictionary<string, string>()));
        var collected = await scope.ServiceProvider.GetRequiredService<IAssistantContextCollector>().CollectAsync(session.Policy,
            new(session.Id, source.ScopeKind, new Dictionary<string, string>()));
        Assert.True(collected.Succeeded, collected.Error?.Message);
        var context = collected.Value!.Attachments;
        await sessions.AddMessageAsync(session.Id, new(
            AssistantMessageRole.User,
            "Explain this workflow.",
            AssistantMessageStatus.Pending,
            "workflow.explain",
            context.Select(item => item.Id).ToArray(),
            context));

        await foreach (var _ in streaming.StreamAsync(session.Id))
        {
        }

        Assert.NotNull(provider.LastMessage);
        Assert.Equal("Explain this workflow.", provider.LastMessage!.Content);
        Assert.Single(provider.LastMessage.Context);
    }

    private sealed class CapturingAssistantProvider : IAssistantProvider
    {
        public string ProviderId => "capturing-test";

        public AssistantProviderMessage? LastMessage { get; private set; }

        public Task<AssistantProviderSession> CreateSessionAsync(AssistantSession session, CancellationToken cancellationToken = default)
            => Task.FromResult(new AssistantProviderSession(session.Id, ProviderId, new Dictionary<string, string>()));

        public async IAsyncEnumerable<AssistantStreamEvent> ContinueTurnAsync(AssistantTurnContext context, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            LastMessage = new AssistantProviderMessage(context.SessionId, context.LatestUserMessage?.Content ?? string.Empty, context.Context);
            yield return new AssistantStreamEvent(Guid.NewGuid().ToString("N"), AssistantStreamEventKind.Completed, null, null, null, DateTimeOffset.UtcNow);
        }

        public Task<AssistantToolApprovalResult> ApproveToolAsync(AssistantProviderToolApprovalRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new AssistantToolApprovalResult(request.Approved, string.Empty));

        public Task<AssistantProviderDiagnostics> GetDiagnosticsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AssistantProviderDiagnostics(
                ProviderId,
                true,
                "available",
                AssistantProviderKind.ProviderSdkBinding,
                [AssistantProviderOperation.Chat, AssistantProviderOperation.Streaming],
                AssistantProviderRiskProfile.ReadOnly,
                new Dictionary<string, string>()));
    }
}
