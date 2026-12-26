using System.Runtime.CompilerServices;
using Elsa.AI.Core.Audit;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Elsa.AI.Proposals;
using Elsa.AI.Sessions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.AI.Tests;

public sealed class AssistantDisclosureProvenanceTests
{
    [Fact]
    public async Task A_legacy_tool_only_user_row_without_disclosure_provenance_cannot_resume_a_delegated_provider()
    {
        var provider = new DelegatedProviderProbe();
        var source = new AssistantTestContextSource("provenance.context", "provenance.module",
            [new("current-context", "provenance.module", "resource-1", "Current resource", "provenance.resource",
                AssistantContextSensitivity.Internal, "selection", "Current authorized evidence", null, new Dictionary<string, string>())
                { ModuleId = "provenance.module" }]);
        using var root = Build(provider, services => services.AddSingleton<IAssistantContextProvider>(source));
        using var scope = root.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<MetadataDroppingSessionStore>();
        var session = await Session(store, provider.ProviderId);
        var old = await store.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "Read the prior resource using the SDK tool loop.",
            AssistantMessageStatus.Completed, null, [], []) { HasDisclosureProvenance = true });
        // An older store format retained the user row but no tool-result journal or assistant text.
        // Its SDK-side transcript may still contain the old result, so an empty context proves nothing.
        store.LegacyMessageId = old.Id;
        var admitted = await scope.ServiceProvider.GetRequiredService<IAssistantContextCollector>().CollectAsync(session.Policy,
            new(session.Id, source.ScopeKind, new Dictionary<string, string>()));
        Assert.True(admitted.Succeeded, admitted.Error?.Message);
        var context = admitted.Value!.Attachments;
        await store.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "Explain the current selection.", AssistantMessageStatus.Pending,
            null, context.Select(item => item.Id).ToArray(), context) { HasDisclosureProvenance = true });

        var events = await Stream(scope, session.Id);

        Assert.Empty(provider.Inputs);
        var error = Assert.Single(events, item => item.Kind == AssistantStreamEventKind.Error).Error;
        Assert.Equal("assistant.history.provenance_unavailable", error?.Code);
        var projectedOld = Assert.Single(await store.ListMessagesAsync(session.Id), item => item.Id == old.Id);
        Assert.Empty(projectedOld.Context);
        Assert.Empty(projectedOld.ToolResults);
        Assert.False(projectedOld.HasDisclosureProvenance);
        Assert.Equal(AssistantMessageStatus.Failed, Assert.Single(await store.ListMessagesAsync(session.Id), item => item.Id != old.Id).Status);
    }

    [Fact]
    public async Task A_custom_store_dropping_tool_journal_provenance_stops_result_delivery_and_retains_the_once_only_effect()
    {
        var tool = new ProposalMutationTool();
        var provider = new DelegatedProviderProbe(tool);
        using var root = Build(provider, services => services.AddSingleton<IAssistantTool>(tool));
        using var scope = root.CreateScope();
        var store = scope.ServiceProvider.GetRequiredService<MetadataDroppingSessionStore>();
        store.DropToolJournalMetadata = true;
        var session = await Session(store, provider.ProviderId, AssistantPolicy.Default with { AutonomyMode = AssistantAutonomyMode.FullAuto });
        await store.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "Update the owned resource.", AssistantMessageStatus.Pending,
            null, [], []) { HasDisclosureProvenance = true });

        var events = await Stream(scope, session.Id);

        Assert.Equal(1, tool.ExecuteCalls);
        Assert.Equal("new", tool.Value);
        Assert.Equal("revision-2", tool.Revision);
        var proposalStore = scope.ServiceProvider.GetRequiredService<InMemoryAssistantProposalStore>();
        var proposal = Assert.Single(proposalStore.Proposals.Values);
        var retained = await scope.ServiceProvider.GetRequiredService<IAssistantProposalService>().FindResultAsync(proposal.Id);
        var receipt = Assert.IsType<AssistantEffectReceipt>(retained?.Receipt);
        Assert.Equal("revision-1", receipt.Before.Revision);
        Assert.Equal(tool.Revision, receipt.After.Revision);
        Assert.Equal(tool.Value, receipt.Evidence.Data.GetProperty("value").GetString());
        Assert.Equal(proposal.PreparedInvocation!.InvocationId, receipt.InvocationId);
        var dropped = Assert.Single(store.DroppedToolRows);
        Assert.Empty(dropped.ToolResults);
        Assert.False(dropped.HasDisclosureProvenance);
        Assert.False(string.IsNullOrWhiteSpace(dropped.DeliveryFingerprint));
        Assert.Single(provider.Inputs);
        Assert.Empty(provider.DeliveredResults);
        Assert.Contains(events, item => item.Kind == AssistantStreamEventKind.Error && item.Error?.Code == "assistant.result.disclosure_unavailable");

        var retry = await Stream(scope, session.Id);

        Assert.Empty(provider.DeliveredResults);
        Assert.Single(provider.Inputs);
        Assert.Equal(1, tool.ExecuteCalls);
        Assert.Equal(retained, await scope.ServiceProvider.GetRequiredService<IAssistantProposalService>().FindResultAsync(proposal.Id));
        Assert.Contains(retry, item => item.Kind == AssistantStreamEventKind.Error);
    }

    private static ServiceProvider Build(DelegatedProviderProbe provider, Action<IServiceCollection>? configure = null)
        => AssistantTestServices.Create(services =>
        {
            services.AddSingleton<IAssistantProvider>(provider);
            services.AddSingleton<MetadataDroppingSessionStore>(sp => new(new InMemoryAssistantSessionService(sp.GetRequiredService<IAssistantAuditSink>())));
            services.Replace(ServiceDescriptor.Singleton<IAssistantSessionService>(sp => sp.GetRequiredService<MetadataDroppingSessionStore>()));
            configure?.Invoke(services);
        });

    private static Task<AssistantSession> Session(IAssistantSessionService sessions, string providerId, AssistantPolicy? policy = null)
        => sessions.CreateAsync(new("tenant-1", "actor-1", "conversation-1", providerId, "explain", null,
            policy ?? AssistantPolicy.Default, new Dictionary<string, string>()));

    private static async Task<List<AssistantStreamEvent>> Stream(IServiceScope scope, string sessionId)
    {
        var events = new List<AssistantStreamEvent>();
        await foreach (var item in scope.ServiceProvider.GetRequiredService<IAssistantStreamingService>().StreamAsync(sessionId))
            events.Add(item);
        return events;
    }

    private sealed class DelegatedProviderProbe(IAssistantTool? tool = null) : IAssistantProvider, IAssistantHarness
    {
        public string ProviderId => "provenance-delegated-probe";
        public AssistantHarnessCapabilities Capabilities => AssistantHarnessCapabilities.Tools;
        public List<AssistantHarnessTurnRequest> Inputs { get; } = [];
        public List<AssistantToolResult> DeliveredResults { get; } = [];

        public async IAsyncEnumerable<AssistantStreamEvent> RunTurnAsync(AssistantHarnessTurnRequest request,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Inputs.Add(request);
            if (tool is not null)
            {
                var invocation = new AssistantToolInvocation("owned-change-call", tool.Descriptor.Name, request.SessionId, request.ActorId,
                    new Dictionary<string, object?> { ["value"] = "new" }, request.Context)
                { TenantId = request.TenantId, TurnId = request.TurnId, Client = request.Client };
                var dispatch = await request.ToolInvoker!.DispatchAsync(invocation, request.Policy, cancellationToken);
                if (dispatch.Result is { } result)
                    DeliveredResults.Add(result);
            }
            await Task.Yield();
            yield return new("delegated-complete", AssistantStreamEventKind.Completed, null, null, null, DateTimeOffset.UtcNow);
        }

        public Task<AssistantProviderSession> CreateSessionAsync(AssistantSession session, CancellationToken cancellationToken = default)
            => Task.FromResult(new AssistantProviderSession(session.Id, ProviderId, new Dictionary<string, string>()));

        public IAsyncEnumerable<AssistantStreamEvent> ContinueTurnAsync(AssistantTurnContext context, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("The engine must use the delegated harness entry point.");

        public Task<AssistantToolApprovalResult> ApproveToolAsync(AssistantProviderToolApprovalRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new AssistantToolApprovalResult(request.Approved, string.Empty));

        public Task<AssistantProviderDiagnostics> GetDiagnosticsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AssistantProviderDiagnostics(ProviderId, true, "available", AssistantProviderKind.ProviderSdkBinding,
                [AssistantProviderOperation.Chat, AssistantProviderOperation.Streaming], AssistantProviderRiskProfile.ReviewRequired, new Dictionary<string, string>()));
    }

    /// <summary>A legacy/custom serialization boundary; all session, tool and effect behavior stays real.</summary>
    private sealed class MetadataDroppingSessionStore(IAssistantSessionService inner) : IAssistantSessionService
    {
        public string? LegacyMessageId { get; set; }
        public bool DropToolJournalMetadata { get; set; }
        public List<AssistantMessage> DroppedToolRows { get; } = [];

        public Task<AssistantSession> CreateAsync(AssistantSessionCreateRequest request, CancellationToken cancellationToken = default)
            => inner.CreateAsync(request, cancellationToken);
        public Task<AssistantSession?> FindAsync(string sessionId, CancellationToken cancellationToken = default)
            => inner.FindAsync(sessionId, cancellationToken);
        public async Task<AssistantMessage> AddMessageAsync(string sessionId, AssistantMessageCreateRequest request, CancellationToken cancellationToken = default)
        {
            var drop = DropToolJournalMetadata && request.Role == AssistantMessageRole.Tool;
            var stored = await inner.AddMessageAsync(sessionId, drop ? request with { ToolResults = [], HasDisclosureProvenance = false } : request, cancellationToken);
            if (drop) DroppedToolRows.Add(stored);
            return Project(stored);
        }
        public async Task<IReadOnlyCollection<AssistantMessage>> ListMessagesAsync(string sessionId, CancellationToken cancellationToken = default)
            => (await inner.ListMessagesAsync(sessionId, cancellationToken)).Select(Project).ToArray();
        public async Task<AssistantMessage?> FindMessageAsync(string sessionId, string messageId, CancellationToken cancellationToken = default)
        {
            var message = await inner.FindMessageAsync(sessionId, messageId, cancellationToken);
            return message is null ? null : Project(message);
        }
        public async Task<AssistantMessage?> FindLatestMessageAsync(string sessionId, AssistantMessageRole? role = null, CancellationToken cancellationToken = default)
        {
            var message = await inner.FindLatestMessageAsync(sessionId, role, cancellationToken);
            return message is null ? null : Project(message);
        }
        public Task SetMessageStatusAsync(string sessionId, string messageId, AssistantMessageStatus status, CancellationToken cancellationToken = default)
            => inner.SetMessageStatusAsync(sessionId, messageId, status, cancellationToken);
        public Task AddContextAsync(string sessionId, IReadOnlyCollection<AssistantContextAttachment> attachments, CancellationToken cancellationToken = default)
            => inner.AddContextAsync(sessionId, attachments, cancellationToken);
        public Task<IReadOnlyCollection<AssistantContextAttachment>> ListContextAsync(string sessionId, CancellationToken cancellationToken = default)
            => inner.ListContextAsync(sessionId, cancellationToken);

        private AssistantMessage Project(AssistantMessage message) => message.Id == LegacyMessageId
            ? message with { ContextAttachmentIds = [], Context = [], ToolResults = [], HasDisclosureProvenance = false }
            : message;
    }
}
