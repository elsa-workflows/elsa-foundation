using System.Runtime.CompilerServices;
using System.Text.Json;
using Elsa.AI.Core;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Elsa.AI.Tools;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Elsa.AI.Tests;

public sealed class AssistantTurnDisclosureTests
{
    [Fact]
    public async Task Review_digest_binds_the_module_declared_disclosure_owner()
    {
        using var fixture = await ProposalFixture.CreateAsync(new ProposalMutationTool());
        var proposal = await fixture.ProposeAsync();
        var prepared = Assert.IsType<AssistantPreparedToolInvocation>(proposal.PreparedInvocation);

        Assert.NotEqual(AssistantInvocationIntegrity.PreparedDigest(prepared),
            AssistantInvocationIntegrity.PreparedDigest(prepared with { DisclosureSourceId = "another-installed-source" }));
        Assert.Equal(0, fixture.Mutation!.ExecuteCalls);
    }

    [Fact]
    public async Task A_module_can_report_creation_from_a_collection_to_its_new_resource_without_generic_same_resource_assumptions()
    {
        var tool = new CreateResourceTool();
        var provider = new CapturingProvider();
        using var root = Build(new CreationSource(tool), provider, services => services.AddSingleton<IAssistantTool>(tool));
        using var scope = root.CreateScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IAssistantSessionService>();
        var proposals = scope.ServiceProvider.GetRequiredService<IAssistantProposalService>();
        var session = await Session(sessions);
        await sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "mutate by creating the requested resource", AssistantMessageStatus.Pending, null, [], []));
        var first = await Collect(scope, session.Id);
        var proposal = Assert.IsType<AssistantActionProposal>(Assert.Single(first, x => x.Kind == AssistantStreamEventKind.ProposalCreated).Payload);
        Assert.True((await proposals.ApproveAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Succeeded);
        Assert.True((await proposals.ExecuteAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Succeeded);

        var resumed = await Collect(scope, session.Id);

        Assert.Equal(AssistantStreamEventKind.Completed, resumed[^1].Kind);
        var delivered = Assert.Single(provider.Inputs[^1].PendingToolResults);
        Assert.Equal("collection", delivered.Receipt!.Before.ResourceType);
        Assert.Null(delivered.Receipt.Before.ResourceId);
        Assert.Equal("item", delivered.Receipt.After.ResourceType);
        Assert.Equal(tool.CreatedResourceId, delivered.Receipt.After.ResourceId);
        Assert.Equal(tool.CreatedResourceId, delivered.Receipt.Evidence.Data.GetProperty("id").GetString());
        Assert.Equal(1, tool.Executions);
    }

    [Fact]
    public async Task Authority_withdrawn_after_acceptance_refuses_before_any_provider_input_and_releases_the_prompt()
    {
        var source = new Source();
        var provider = new CapturingProvider();
        using var root = Build(source, provider);
        using var scope = root.CreateScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IAssistantSessionService>();
        var session = await Session(sessions);
        await Post(scope, session.Id, "explain");
        source.Allowed = false;

        var events = await Collect(scope, session.Id);

        Assert.Empty(provider.Inputs);
        Assert.Equal("assistant.context.incomplete", Assert.Single(events, x => x.Kind == AssistantStreamEventKind.Error).Error?.Code);
        var admitted = Assert.IsType<AssistantContextContribution>(Assert.Single(events, x => x.Kind == AssistantStreamEventKind.ContextAdmitted).Payload);
        Assert.Empty(admitted.Attachments);
        Assert.True(Assert.Single(admitted.Diagnostics).Required);
        Assert.Equal(AssistantMessageStatus.Failed, Assert.Single(await sessions.ListMessagesAsync(session.Id)).Status);
        await sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "another request", AssistantMessageStatus.Pending, null, [], []));
    }

    [Fact]
    public async Task Historical_resource_derived_assistant_text_requires_current_owner_authority_even_when_new_prompt_has_no_context()
    {
        var source = new Source();
        var provider = new CapturingProvider();
        using var root = Build(source, provider);
        using var scope = root.CreateScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IAssistantSessionService>();
        var session = await Session(sessions);
        await Post(scope, session.Id, "explain");
        Assert.Equal(AssistantStreamEventKind.Completed, (await Collect(scope, session.Id))[^1].Kind);
        var assistant = Assert.Single(await sessions.ListMessagesAsync(session.Id), x => x.Role == AssistantMessageRole.Assistant && x.Content.Length > 0);
        Assert.Equal(source.Descriptor.Id, Assert.Single(assistant.Context).ContributorId);
        Assert.Single(provider.Inputs);
        source.Allowed = false;
        await sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "continue discussion", AssistantMessageStatus.Pending, null, [], []));

        var denied = await Collect(scope, session.Id);

        Assert.Single(provider.Inputs);
        Assert.Contains(denied, x => x.Kind == AssistantStreamEventKind.Error);
        Assert.True(source.HistoricalChecks > 0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Unknown_provenance_or_default_unsupported_source_cannot_disclose_retained_evidence(bool defaultHook)
    {
        var provider = new CapturingProvider();
        var source = new Source();
        using var root = Build(defaultHook ? new UnsupportedSource() : source, provider);
        using var scope = root.CreateScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IAssistantSessionService>();
        var session = await Session(sessions);
        var attachment = Source.Attachment() with { ContributorId = defaultHook ? "source" : "removed-source" };
        await sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "explain", AssistantMessageStatus.Pending, null, [attachment.Id], [attachment]));

        var events = await Collect(scope, session.Id);

        Assert.Empty(provider.Inputs);
        Assert.Contains(events, x => x.Kind == AssistantStreamEventKind.Error);
    }

    [Fact]
    public async Task Accepted_effect_receipt_stays_true_when_current_tool_authority_blocks_continuation()
    {
        var tool = new ApplyChangeTool();
        var authority = new Authority();
        var provider = new CapturingProvider();
        using var root = Build(new Source(), provider, services =>
        {
            services.AddSingleton<IAssistantTool>(tool);
            services.Replace(ServiceDescriptor.Scoped<IAssistantToolAuthorizer>(_ => authority));
        });
        using var scope = root.CreateScope();
        var sessions = scope.ServiceProvider.GetRequiredService<IAssistantSessionService>();
        var proposals = scope.ServiceProvider.GetRequiredService<IAssistantProposalService>();
        var session = await Session(sessions);
        await sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "mutate the resource", AssistantMessageStatus.Pending, null, [], []));
        var first = await Collect(scope, session.Id);
        var proposal = Assert.IsType<AssistantActionProposal>(Assert.Single(first, x => x.Kind == AssistantStreamEventKind.ProposalCreated).Payload);
        Assert.True((await proposals.ApproveAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Succeeded);
        var execution = await proposals.ExecuteAsync(proposal.Id, session.ActorId, proposal.BaseRevision);
        Assert.True(execution.Succeeded);
        var stored = await proposals.FindResultAsync(proposal.Id);
        Assert.NotNull(stored?.Receipt);
        var callsBefore = provider.Inputs.Count;
        authority.Allowed = false;

        var denied = await Collect(scope, session.Id);

        Assert.Equal(callsBefore, provider.Inputs.Count);
        Assert.Equal("assistant.result.disclosure_denied", Assert.Single(denied, x => x.Kind == AssistantStreamEventKind.Error).Error?.Code);
        Assert.Equal(stored, await proposals.FindResultAsync(proposal.Id));
        Assert.Equal(1, tool.Invocations);
        Assert.Contains(await sessions.ListMessagesAsync(session.Id), x => x.Role == AssistantMessageRole.Tool
            && x.ToolResults.Any(value => value.Receipt == stored!.Receipt));
    }

    private static ServiceProvider Build(IAssistantContextProvider source, CapturingProvider provider, Action<IServiceCollection>? configure = null)
        => AssistantTestServices.Create(services =>
        {
            services.AddSingleton<IAssistantProvider>(provider);
            services.AddScoped<IAssistantContextProvider>(_ => source);
            configure?.Invoke(services);
        });

    private static Task<AssistantSession> Session(IAssistantSessionService sessions)
        => sessions.CreateAsync(new("tenant", "actor", "conversation", DeterministicAssistantProvider.Id, "explain", null, AssistantPolicy.Default, new Dictionary<string, string>()));

    private static async Task Post(IServiceScope scope, string sessionId, string text)
    {
        var result = await scope.ServiceProvider.GetRequiredService<IAssistantContextCollector>().CollectAsync(AssistantPolicy.Default,
            new(sessionId, "*", new Dictionary<string, string>()));
        Assert.True(result.Succeeded);
        var context = result.Value!.Attachments;
        await scope.ServiceProvider.GetRequiredService<IAssistantSessionService>().AddMessageAsync(sessionId,
            new(AssistantMessageRole.User, text, AssistantMessageStatus.Pending, null, context.Select(x => x.Id).ToArray(), context));
    }

    private static async Task<List<AssistantStreamEvent>> Collect(IServiceScope scope, string sessionId)
    {
        var events = new List<AssistantStreamEvent>();
        await foreach (var item in scope.ServiceProvider.GetRequiredService<IAssistantStreamingService>().StreamAsync(sessionId)) events.Add(item);
        return events;
    }

    private sealed class Source : IAssistantContextProvider
    {
        public bool Allowed { get; set; } = true;
        public int HistoricalChecks { get; private set; }
        public AssistantContextProviderDescriptor Descriptor { get; } = new("source", "resource.module", "*", ["resource.context"], ["1"], ["resource"]);
        public ValueTask<AssistantContextContribution> CollectAsync(AssistantContextRequest request, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new AssistantContextContribution([Attachment() with { ContributorId = "forged-source" }], []));
        public ValueTask<AssistantContextContribution> AdmitDisclosureAsync(AssistantContextDisclosureRequest request, CancellationToken cancellationToken = default)
        {
            if (request.IsHistorical) HistoricalChecks++;
            return ValueTask.FromResult(Allowed ? new AssistantContextContribution(request.Context, [])
                : new([], [new(Descriptor.Id, "resource.permission_denied", "Current read authority is required.", true)]));
        }
        public static AssistantContextAttachment Attachment() => new("resource-context", "resource.module", "resource", "Resource", "resource.context",
            AssistantContextSensitivity.Internal, "resource", "Authorized resource summary", null, new Dictionary<string, string>())
        { ModuleId = "resource.module", SchemaVersion = "1", Target = new("resource.module", "resource", "resource", "revision-1") };
    }

    private sealed class UnsupportedSource : IAssistantContextProvider
    {
        public AssistantContextProviderDescriptor Descriptor { get; } = new("source", "resource.module", "*", ["resource.context"], ["1"], ["resource"]);
        public ValueTask<AssistantContextContribution> CollectAsync(AssistantContextRequest request, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new AssistantContextContribution([], []));
    }

    private sealed class CreateResourceTool : IAssistantTool
    {
        public int Executions { get; private set; }
        public string? CreatedResourceId { get; private set; }
        public AssistantToolDescriptor Descriptor { get; } = new("apply-change", "Create owned item", "Creates an item in the module-owned collection.",
            AssistantToolMutability.Mutating, AssistantRisk.ReviewRequired, "{}", [], [])
        { ModuleId = "creation.module", DisclosureSourceId = "creation.source" };
        public Task<AssistantResult<AssistantToolPreparation>> PrepareAsync(AssistantToolInvocation invocation, CancellationToken cancellationToken = default)
            => Task.FromResult(AssistantResult<AssistantToolPreparation>.Success(new(new("creation.module", "collection", null, "revision-1"),
                JsonSerializer.SerializeToElement(new { }), AssistantRisk.ReviewRequired, new("creation.preview", "1", JsonSerializer.SerializeToElement(new { })), true)));
        public Task<AssistantResult<AssistantToolResult>> ExecuteAsync(AssistantPreparedToolInvocation invocation, CancellationToken cancellationToken = default)
        {
            Executions++;
            CreatedResourceId = Guid.NewGuid().ToString("N");
            var observed = new AssistantPayload("creation.item", "1", JsonSerializer.SerializeToElement(new { id = CreatedResourceId }));
            return Task.FromResult(AssistantResult<AssistantToolResult>.Success(new(invocation.ToolCallId, Descriptor.Name, true, "Created the module-owned item.", observed)
            { Receipt = new(invocation.InvocationId, invocation.Target!, new("creation.module", "item", CreatedResourceId, "revision-1"), AssistantEffectScope.ServerPersisted, observed) }));
        }
    }

    private sealed class CreationSource(CreateResourceTool tool) : IAssistantContextProvider
    {
        public AssistantContextProviderDescriptor Descriptor { get; } = new("creation.source", "creation.module", "creation", [], ["1"], ["collection", "item"]);
        public ValueTask<AssistantContextContribution> CollectAsync(AssistantContextRequest request, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new AssistantContextContribution([], []));
        public ValueTask<AssistantContextContribution> AdmitDisclosureAsync(AssistantContextDisclosureRequest request, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(request.Results.All(x => x.Receipt is { } receipt && receipt.After.ResourceId == tool.CreatedResourceId
                    && !string.IsNullOrEmpty(tool.CreatedResourceId) && x.Payload?.Data.GetProperty("id").GetString() == tool.CreatedResourceId)
                ? new AssistantContextContribution([], [])
                : new([], [new(Descriptor.Id, "creation.not_owned", "The result does not identify an observed item in this module.", true)]));
    }

    private sealed class Authority : IAssistantToolAuthorizer
    {
        public bool Allowed { get; set; } = true;
        public Task<AssistantPolicyDecision> AuthorizeAsync(AssistantToolDescriptor tool, string actorId, string tenantId, AssistantResourceTarget? target, CancellationToken cancellationToken = default)
            => Task.FromResult(new AssistantPolicyDecision(Allowed, Allowed ? [] : [new("test.denied", "Current authority denied.")]));
    }

    private sealed class CapturingProvider : IAssistantProvider
    {
        private readonly DeterministicAssistantProvider _inner = new();
        public string ProviderId => _inner.ProviderId;
        public List<AssistantTurnContext> Inputs { get; } = [];
        public Task<AssistantProviderSession> CreateSessionAsync(AssistantSession session, CancellationToken cancellationToken = default) => _inner.CreateSessionAsync(session, cancellationToken);
        public async IAsyncEnumerable<AssistantStreamEvent> ContinueTurnAsync(AssistantTurnContext context, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Inputs.Add(context);
            await foreach (var item in _inner.ContinueTurnAsync(context, cancellationToken)) yield return item;
        }
        public Task<AssistantToolApprovalResult> ApproveToolAsync(AssistantProviderToolApprovalRequest request, CancellationToken cancellationToken = default) => _inner.ApproveToolAsync(request, cancellationToken);
        public Task<AssistantProviderDiagnostics> GetDiagnosticsAsync(CancellationToken cancellationToken = default) => _inner.GetDiagnosticsAsync(cancellationToken);
    }
}
