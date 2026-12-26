using System.Runtime.CompilerServices;
using Elsa.AI.Core;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Elsa.AI.Proposals;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.AI.Tests;

public sealed class AssistantModuleToolAuthorityTests
{
    [Fact]
    public async Task Module_authority_can_withhold_a_tool_from_provider_advertisement_despite_host_permission()
    {
        using var fixture = new Fixture();
        fixture.Tool.Allowed = false;
        var session = await fixture.Session();
        await fixture.Sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "Explain the current resource.", AssistantMessageStatus.Pending, null, [], []));

        await foreach (var _ in fixture.Services.GetRequiredService<IAssistantStreamingService>().StreamAsync(session.Id)) { }

        Assert.Empty(Assert.Single(fixture.Provider.Inputs).AvailableTools);
        Assert.True(fixture.Tool.AuthorityCalls > 0);
        Assert.Equal(0, fixture.Tool.Inner.PrepareCalls);
        Assert.Equal(0, fixture.Tool.Inner.ExecuteCalls);
    }

    [Fact]
    public async Task Module_authority_refuses_direct_full_auto_execution_before_any_effect()
    {
        using var fixture = new Fixture();
        fixture.Tool.Allowed = false;
        var session = await fixture.Session();

        var dispatch = await fixture.Invoke(session);

        Assert.Equal(AssistantToolDispatchOutcome.Denied, dispatch.Outcome);
        Assert.Equal("assistant.tool.forbidden", dispatch.Error?.Code);
        Assert.Equal(0, fixture.Tool.Inner.ExecuteCalls);
        Assert.Equal("initial", fixture.Tool.Inner.Value);
    }

    [Fact]
    public async Task Module_authority_is_rechecked_after_genuine_approval_before_dispatch()
    {
        using var fixture = new Fixture();
        var session = await fixture.Session(review: true);
        var dispatch = await fixture.Invoke(session);
        var proposal = Assert.IsType<AssistantActionProposal>(dispatch.Proposal);
        var approved = await fixture.Proposals.ApproveAsync(proposal.Id, session.ActorId, proposal.BaseRevision);
        Assert.True(approved.Succeeded, approved.Error?.Message);
        fixture.Tool.Allowed = false;

        var result = await fixture.Proposals.ExecuteAsync(proposal.Id, session.ActorId, proposal.BaseRevision);

        Assert.False(result.Succeeded);
        Assert.Equal("assistant.proposal.forbidden", result.Error?.Code);
        Assert.Equal(0, fixture.Tool.Inner.ExecuteCalls);
        Assert.Equal("initial", fixture.Tool.Inner.Value);
    }

    [Fact]
    public async Task A_duplicate_delivery_cannot_return_a_retained_outcome_after_module_authority_is_lost()
    {
        using var fixture = new Fixture();
        var session = await fixture.Session();
        var first = await fixture.Invoke(session);
        Assert.Equal(AssistantToolDispatchOutcome.Executed, first.Outcome);
        var receipt = Assert.IsType<AssistantEffectReceipt>(first.Result?.Receipt);
        fixture.Tool.Allowed = false;

        var duplicate = await fixture.Invoke(session);

        Assert.Equal(AssistantToolDispatchOutcome.Denied, duplicate.Outcome);
        Assert.Equal("assistant.tool.forbidden", duplicate.Error?.Code);
        Assert.Null(duplicate.Result);
        Assert.Equal(1, fixture.Tool.Inner.ExecuteCalls);
        Assert.Equal("new", fixture.Tool.Inner.Value);
        var original = Assert.Single(fixture.Services.GetRequiredService<InMemoryAssistantProposalStore>().Proposals.Values);
        Assert.Equal(receipt, (await fixture.Proposals.FindResultAsync(original.Id))?.Receipt);
    }

    [Fact]
    public async Task A_module_permitting_the_target_keeps_the_existing_once_only_effect_and_receipt()
    {
        using var fixture = new Fixture();
        var session = await fixture.Session();

        var dispatch = await fixture.Invoke(session);

        Assert.Equal(AssistantToolDispatchOutcome.Executed, dispatch.Outcome);
        Assert.True(fixture.Tool.AuthorityCalls > 0);
        Assert.Equal(1, fixture.Tool.Inner.ExecuteCalls);
        Assert.Equal("new", fixture.Tool.Inner.Value);
        Assert.Equal(fixture.Tool.Inner.Revision, dispatch.Result?.Receipt?.After.Revision);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ServiceProvider root;
        private readonly IServiceScope scope;
        internal OwnerTool Tool { get; } = new();
        internal ProviderProbe Provider { get; } = new();
        internal IServiceProvider Services => scope.ServiceProvider;
        internal IAssistantSessionService Sessions => Services.GetRequiredService<IAssistantSessionService>();
        internal IAssistantProposalService Proposals => Services.GetRequiredService<IAssistantProposalService>();
        internal Fixture()
        {
            root = AssistantTestServices.Create(services =>
            {
                services.AddSingleton<IAssistantTool>(Tool);
                services.AddSingleton<IAssistantProvider>(Provider);
            });
            scope = root.CreateScope();
        }
        internal Task<AssistantSession> Session(bool review = false) => Sessions.CreateAsync(new("tenant-1", "actor-1", "conversation",
            Provider.ProviderId, "build", null, AssistantPolicy.Default with
            { AutonomyMode = review ? AssistantAutonomyMode.AutoReadOnly : AssistantAutonomyMode.FullAuto }, new Dictionary<string, string>()));
        internal Task<AssistantToolDispatch> Invoke(AssistantSession session) => Services.GetRequiredService<IAssistantToolInvoker>().DispatchAsync(
            new("original-call", Tool.Descriptor.Name, session.Id, session.ActorId, new Dictionary<string, object?> { ["value"] = "new" }, [])
            { TenantId = session.TenantId, TurnId = "original-turn" }, session.Policy);
        public void Dispose() { scope.Dispose(); root.Dispose(); }
    }

    private sealed class OwnerTool : IAssistantTool, IAssistantToolAuthorization
    {
        internal ProposalMutationTool Inner { get; } = new();
        internal bool Allowed { get; set; } = true;
        internal int AuthorityCalls { get; private set; }
        public AssistantToolDescriptor Descriptor => Inner.Descriptor;
        public ValueTask<AssistantPolicyDecision> AuthorizeAsync(string actorId, string tenantId, AssistantResourceTarget? target,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AuthorityCalls++;
            return ValueTask.FromResult(Allowed ? new AssistantPolicyDecision(true, [])
                : new(false, [new("module.resource.denied", "The owning module withholds access to this resource.")]));
        }
        public Task<AssistantResult<AssistantToolPreparation>> PrepareAsync(AssistantToolInvocation invocation, CancellationToken cancellationToken = default)
            => Inner.PrepareAsync(invocation, cancellationToken);
        public Task<AssistantResult<AssistantToolResult>> ExecuteAsync(AssistantPreparedToolInvocation invocation, CancellationToken cancellationToken = default)
            => Inner.ExecuteAsync(invocation, cancellationToken);
    }

    private sealed class ProviderProbe : IAssistantProvider
    {
        public string ProviderId => "module-authority-probe";
        internal List<AssistantTurnContext> Inputs { get; } = [];
        public Task<AssistantProviderSession> CreateSessionAsync(AssistantSession session, CancellationToken cancellationToken = default)
            => Task.FromResult(new AssistantProviderSession(session.Id, ProviderId, new Dictionary<string, string>()));
        public async IAsyncEnumerable<AssistantStreamEvent> ContinueTurnAsync(AssistantTurnContext context,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Inputs.Add(context);
            await Task.Yield();
            yield return new("complete", AssistantStreamEventKind.Completed, null, null, null, DateTimeOffset.UtcNow);
        }
        public Task<AssistantToolApprovalResult> ApproveToolAsync(AssistantProviderToolApprovalRequest request, CancellationToken cancellationToken = default)
            => Task.FromResult(new AssistantToolApprovalResult(request.Approved, string.Empty));
        public Task<AssistantProviderDiagnostics> GetDiagnosticsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult(new AssistantProviderDiagnostics(ProviderId, true, "available", AssistantProviderKind.ProviderSdkBinding,
                [AssistantProviderOperation.Chat], AssistantProviderRiskProfile.ReviewRequired, new Dictionary<string, string>()));
    }
}
