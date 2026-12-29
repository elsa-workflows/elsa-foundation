using System.Runtime.CompilerServices;
using System.Text.Json;
using Elsa.AI.Core;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Elsa.AI.GitHubCopilot;
using Elsa.AI.Policy;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Elsa.AI.Tests;

public sealed class AssistantDisclosureBoundaryTests
{
    private const string ModuleId = "boundary.module";
    private const string SourceId = "boundary.source";
    private const string ToolName = "boundary_change";
    private const string PrivateOutcome = "MODULE_OUTCOME_REQUIRES_CURRENT_READ_AUTHORITY";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Host_driven_result_is_withheld_after_the_effect_when_read_authority_or_host_policy_changes(bool hostPolicy)
    {
        using var fixture = new Fixture();
        fixture.Provider.EmitPrefix = true;
        fixture.Tool.AfterEffect = () => { if (hostPolicy) fixture.Policy.DenyTool = true; else fixture.Source.Allowed = false; };
        var session = await fixture.CreateSession();
        await fixture.Post(session, true);

        var events = await fixture.Stream(session.Id);

        Assert.Equal(1, fixture.Tool.Executions);
        Assert.NotNull(fixture.Tool.Receipt);
        Assert.Single(fixture.Provider.Inputs);
        Assert.Contains(events, item => item.Kind is AssistantStreamEventKind.Error or AssistantStreamEventKind.TurnCancelled);
        Assert.DoesNotContain(fixture.Provider.Inputs, input => JsonSerializer.Serialize(input).Contains(PrivateOutcome, StringComparison.Ordinal));
        await fixture.AssertRetainedReceipt(session.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Actual_Copilot_callback_does_not_return_the_newly_forbidden_result_to_the_SDK(bool hostPolicy)
    {
        using var fixture = new Fixture(copilot: true);
        fixture.Tool.AfterEffect = () => { if (hostPolicy) fixture.Policy.DenyTool = true; else fixture.Source.Allowed = false; };
        var session = await fixture.CreateSession();
        await fixture.Post(session, true);

        var events = await fixture.Stream(session.Id);

        Assert.Equal(1, fixture.Tool.Executions);
        Assert.True(fixture.Sdk.CallbackAttempted);
        Assert.True(fixture.Sdk.CancellationObserved || fixture.Sdk.Aborted);
        Assert.DoesNotContain(PrivateOutcome, fixture.Sdk.Returned ?? string.Empty);
        Assert.DoesNotContain(PrivateOutcome, fixture.Sdk.CallbackError?.ToString() ?? string.Empty);
        Assert.Contains(events, item => item.Kind is AssistantStreamEventKind.Error or AssistantStreamEventKind.TurnCancelled);
        await fixture.AssertRetainedReceipt(session.Id);
    }

    [Theory]
    [InlineData("tool-only")]
    [InlineData("error")]
    [InlineData("cancelled")]
    public async Task Tool_evidence_without_assistant_text_survives_the_terminal_path_and_protects_later_history(string terminal)
    {
        using var cancellation = new CancellationTokenSource();
        using var fixture = new Fixture();
        fixture.Provider.Terminal = terminal;
        if (terminal == "cancelled") fixture.Provider.BeforeResultResponse = cancellation.Cancel;
        var session = await fixture.CreateSession();
        await fixture.Post(session, false);

        var first = await fixture.Stream(session.Id, cancellation.Token);

        Assert.Equal(1, fixture.Tool.Executions);
        Assert.DoesNotContain(first, item => item.Kind == AssistantStreamEventKind.MessageDelta);
        await fixture.AssertRetainedReceipt(session.Id);
        var inputsBefore = fixture.Provider.Inputs.Count;
        fixture.Source.Allowed = false;
        fixture.Provider.BeforeResultResponse = null;
        await fixture.Post(session, false);

        var denied = await fixture.Stream(session.Id);

        Assert.Equal(inputsBefore, fixture.Provider.Inputs.Count);
        Assert.Contains(denied, item => item.Kind == AssistantStreamEventKind.Error);
        Assert.Contains(fixture.Source.Disclosures, request => request.IsHistorical && request.Results.Count > 0);
        Assert.Equal(1, fixture.Tool.Executions);
    }

    [Fact]
    public async Task Actual_Copilot_tool_only_outcome_is_journaled_and_new_authority_blocks_SDK_session_reuse()
    {
        using var fixture = new Fixture(copilot: true, includeContext: false);
        var session = await fixture.CreateSession();
        await fixture.Post(session, false);

        var first = await fixture.Stream(session.Id);

        Assert.Contains(first, item => item.Kind == AssistantStreamEventKind.Completed);
        Assert.DoesNotContain(first, item => item.Kind == AssistantStreamEventKind.MessageDelta);
        Assert.Contains(PrivateOutcome, fixture.Sdk.Returned ?? string.Empty);
        await fixture.AssertRetainedReceipt(session.Id);
        var sdkTurns = fixture.Sdk.Turns;
        fixture.Source.Allowed = false;
        await fixture.Post(session, false);

        var denied = await fixture.Stream(session.Id);

        Assert.Equal(sdkTurns, fixture.Sdk.Turns);
        Assert.Contains(denied, item => item.Kind == AssistantStreamEventKind.Error);
        Assert.Contains(fixture.Source.Disclosures, request => request.IsHistorical && request.Results.Count > 0);
        Assert.Equal(1, fixture.Tool.Executions);
    }

    [Fact]
    public async Task A_result_without_context_is_admitted_by_its_exact_source_instead_of_skipping_owner_authority()
    {
        var decoy = new Source("same-module-unrelated-source", false);
        using var fixture = new Fixture(extraSource: decoy, includeContext: false);
        var session = await fixture.CreateSession();
        var result = await fixture.Dispatch(session, []);
        fixture.Source.Allowed = false;
        fixture.Source.Disclosures.Clear();

        var admitted = await fixture.Collector.CollectAsync(session.Policy, new(session.Id, string.Empty, new Dictionary<string, string>())
        { Disclosure = new(session.Id, [], [result], true) });

        Assert.False(admitted.Succeeded);
        var disclosure = Assert.Single(fixture.Source.Disclosures);
        Assert.Empty(disclosure.Context);
        Assert.Equal(result, Assert.Single(disclosure.Results));
        Assert.Empty(decoy.Disclosures);
        Assert.Equal(SourceId, result.Access?.DisclosureSourceId);
        Assert.False(string.IsNullOrWhiteSpace(result.Access?.InvocationId));
        Assert.Equal(1, fixture.Tool.Executions);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Receipt_projection_to_public_guidance_cannot_bypass_policy_on_the_original_resource(bool sensitivity)
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateSession();
        var original = await fixture.Context(session.Id);
        var result = await fixture.Dispatch(session, original);
        fixture.Source.GuidanceOnly = true;
        var restricted = sensitivity
            ? session.Policy with { MaxContextSensitivity = AssistantContextSensitivity.Public }
            : session.Policy with { AllowedContextKinds = ["boundary.guidance"] };

        var admitted = await fixture.Collector.CollectAsync(restricted, new(session.Id, string.Empty, new Dictionary<string, string>())
        { Disclosure = new(session.Id, original, [result], true) });

        Assert.False(admitted.Succeeded);
        Assert.Equal(1, fixture.Tool.Executions);
        Assert.NotNull(fixture.Tool.Receipt);
        Assert.Equal("revision-2", fixture.Tool.Receipt.After.Revision);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Throwing_authority_during_admission_releases_a_new_prompt_or_preserves_the_accepted_receipt_pause(bool receiptPause)
    {
        using var fixture = new Fixture();
        var session = await fixture.CreateSession(review: receiptPause);
        AssistantPausedTurn? pause = null;
        AssistantToolResult? accepted = null;
        if (receiptPause)
        {
            await fixture.Post(session, true);
            var first = await fixture.Stream(session.Id);
            var proposal = Assert.IsType<AssistantActionProposal>(Assert.Single(first, item => item.Kind == AssistantStreamEventKind.ProposalCreated).Payload);
            Assert.True((await fixture.Proposals.ApproveAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Succeeded);
            Assert.True((await fixture.Proposals.ExecuteAsync(proposal.Id, session.ActorId, proposal.BaseRevision)).Succeeded);
            accepted = await fixture.Proposals.FindResultAsync(proposal.Id);
            Assert.NotNull(accepted?.Receipt);
            pause = await fixture.Pauses.FindAsync(session.Id);
            Assert.NotNull(pause);
        }
        else
        {
            accepted = await fixture.Dispatch(session, []);
            await fixture.Sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.Tool, "Retained owner outcome", AssistantMessageStatus.Completed, null, [], []) { ToolResults = [accepted] });
            await fixture.Post(session, false);
        }
        fixture.Authority.Throw = true;
        var error = await Record.ExceptionAsync(async () => await fixture.Stream(session.Id));
        var domain = Assert.IsType<AssistantContributionException>(error);
        Assert.IsType<InvalidOperationException>(domain.InnerException);
        Assert.Contains(session.Id, domain.Message, StringComparison.Ordinal);
        Assert.False(fixture.Turns.IsActive(session.Id));

        if (receiptPause)
        {
            Assert.Equal(pause, await fixture.Pauses.FindAsync(session.Id));
            Assert.Equal(accepted, await fixture.Proposals.FindResultAsync(pause!.ProposalId));
            Assert.Equal(1, fixture.Tool.Executions);
        }
        else
        {
            var prompt = Assert.Single(await fixture.Sessions.ListMessagesAsync(session.Id), message => message.Role == AssistantMessageRole.User);
            Assert.DoesNotContain(prompt.Status, new[] { AssistantMessageStatus.Pending, AssistantMessageStatus.Streaming });
            await fixture.Post(session, false);
            await fixture.AssertRetainedReceipt(session.Id);
        }
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ServiceProvider root;
        private readonly IServiceScope scope;
        private readonly bool copilot;
        internal Source Source { get; }
        internal Authority Authority { get; } = new();
        internal PolicyGate Policy { get; } = new();
        internal EffectTool Tool { get; } = new();
        internal ScriptedProvider Provider { get; } = new();
        internal SdkSession Sdk { get; } = new();
        internal IAssistantSessionService Sessions => scope.ServiceProvider.GetRequiredService<IAssistantSessionService>();
        internal IAssistantContextCollector Collector => scope.ServiceProvider.GetRequiredService<IAssistantContextCollector>();
        internal IAssistantProposalService Proposals => scope.ServiceProvider.GetRequiredService<IAssistantProposalService>();
        internal IAssistantTurnStateStore Pauses => scope.ServiceProvider.GetRequiredService<IAssistantTurnStateStore>();
        internal IAssistantTurnRegistry Turns => scope.ServiceProvider.GetRequiredService<IAssistantTurnRegistry>();
        internal Fixture(bool copilot = false, Source? extraSource = null, bool includeContext = true)
        {
            this.copilot = copilot;
            Source = new(SourceId, includeContext);
            root = AssistantTestServices.Create(services =>
            {
                services.AddSingleton<IAssistantTool>(Tool);
                services.AddScoped<IAssistantContextProvider>(_ => Source);
                if (extraSource is not null) services.AddScoped<IAssistantContextProvider>(_ => extraSource);
                services.Replace(ServiceDescriptor.Scoped<IAssistantToolAuthorizer>(_ => Authority));
                services.Replace(ServiceDescriptor.Scoped<IAssistantPolicyEvaluator>(_ => Policy));
                if (copilot)
                    services.AddScoped<IAssistantProvider>(provider => new AssistantGitHubCopilotProvider(new SdkFactory(Sdk),
                        Options.Create(new AssistantGitHubCopilotOptions { Enabled = true, GitHubToken = Guid.NewGuid().ToString("N") }),
                        provider.GetRequiredService<IAssistantToolInvoker>(), NullLogger<AssistantGitHubCopilotProvider>.Instance));
                else services.AddSingleton<IAssistantProvider>(Provider);
            });
            scope = root.CreateScope();
        }
        internal Task<AssistantSession> CreateSession(bool review = false)
            => Sessions.CreateAsync(new("tenant", "actor", "conversation", copilot ? "github-copilot" : Provider.ProviderId, "explain", null,
                review ? AssistantPolicy.Default : AssistantPolicy.Default with { AutonomyMode = AssistantAutonomyMode.FullAuto }, new Dictionary<string, string>()));
        internal async Task<IReadOnlyCollection<AssistantContextAttachment>> Context(string sessionId)
        {
            var context = await Collector.CollectAsync(AssistantPolicy.Default, new(sessionId, "*", new Dictionary<string, string>()));
            Assert.True(context.Succeeded);
            return context.Value!.Attachments;
        }
        internal async Task Post(AssistantSession session, bool context)
        {
            IReadOnlyCollection<AssistantContextAttachment> attachments = context ? await Context(session.Id) : [];
            await Sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "Apply the declared resource operation", AssistantMessageStatus.Pending, null,
                attachments.Select(item => item.Id).ToArray(), attachments));
        }
        internal async Task<List<AssistantStreamEvent>> Stream(string sessionId, CancellationToken token = default)
        {
            using var bound = CancellationTokenSource.CreateLinkedTokenSource(token);
            try { return await Read(sessionId, bound.Token).WaitAsync(TimeSpan.FromSeconds(5)); }
            finally { bound.Cancel(); }
        }
        private async Task<List<AssistantStreamEvent>> Read(string sessionId, CancellationToken token)
        {
            var events = new List<AssistantStreamEvent>();
            await foreach (var item in scope.ServiceProvider.GetRequiredService<IAssistantStreamingService>().StreamAsync(sessionId, token)) events.Add(item);
            return events;
        }
        internal async Task<AssistantToolResult> Dispatch(AssistantSession session, IReadOnlyCollection<AssistantContextAttachment> context)
        {
            var invocation = new AssistantToolInvocation("direct-call", ToolName, session.Id, session.ActorId, new Dictionary<string, object?>(), context)
            { TurnId = "direct-turn", TenantId = session.TenantId };
            var dispatch = await scope.ServiceProvider.GetRequiredService<IAssistantToolInvoker>().DispatchAsync(invocation, session.Policy);
            Assert.Equal(AssistantToolDispatchOutcome.Executed, dispatch.Outcome);
            return Assert.IsType<AssistantToolResult>(dispatch.Result);
        }
        internal async Task AssertRetainedReceipt(string sessionId)
        {
            var results = (await Sessions.ListMessagesAsync(sessionId)).SelectMany(message => message.ToolResults).ToArray();
            var retained = Assert.Single(results.Where(result => result.Receipt?.InvocationId == Tool.Receipt?.InvocationId)
                .DistinctBy(result => result.Access?.InvocationId));
            Assert.Equal(Tool.Receipt, retained.Receipt);
            Assert.Equal(SourceId, retained.Access?.DisclosureSourceId);
            Assert.Equal(retained.Receipt!.InvocationId, retained.Access?.InvocationId);
            Assert.Equal(1, Tool.Executions);
        }
        public void Dispose() { scope.Dispose(); root.Dispose(); }
    }

    private sealed class Source(string id, bool includeContext) : IAssistantContextProvider
    {
        internal bool Allowed = true;
        internal bool GuidanceOnly;
        internal List<AssistantContextDisclosureRequest> Disclosures { get; } = [];
        public AssistantContextProviderDescriptor Descriptor { get; } = new(id, ModuleId, "*", ["boundary.resource", "boundary.guidance"], ["1"], ["boundary-resource"]);
        public ValueTask<AssistantContextContribution> CollectAsync(AssistantContextRequest request, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new AssistantContextContribution(includeContext ? [Resource()] : [], []));
        public ValueTask<AssistantContextContribution> AdmitDisclosureAsync(AssistantContextDisclosureRequest request, CancellationToken cancellationToken = default)
        {
            Disclosures.Add(request);
            if (!Allowed || request.Results.Any(result => result.Access?.DisclosureSourceId != id))
                return ValueTask.FromResult(new AssistantContextContribution([], [new(id, "boundary.read_denied", "Current resource read authority is required.", true)]));
            return ValueTask.FromResult(new AssistantContextContribution(GuidanceOnly
                ? [new("guidance", ModuleId, null, "Installed guidance", "boundary.guidance", AssistantContextSensitivity.Public, "guidance", "Public installed guidance", null, new Dictionary<string, string>())
                    { ModuleId = ModuleId, Origin = AssistantContextOrigin.InstalledGuidance }]
                : request.Context, []));
        }
        private static AssistantContextAttachment Resource() => new("resource", ModuleId, "one", "Owner resource", "boundary.resource", AssistantContextSensitivity.Internal,
            "resource", "Bounded owner evidence", AssistantJsonData.From(new { resourceValue = "original-value" }), new Dictionary<string, string>())
        { ModuleId = ModuleId, Target = new(ModuleId, "boundary-resource", "one", "revision-1") };
    }

    private sealed class Authority : IAssistantToolAuthorizer
    {
        internal bool Throw;
        public Task<AssistantPolicyDecision> AuthorizeAsync(AssistantToolDescriptor tool, string actorId, string tenantId, AssistantResourceTarget? target, CancellationToken cancellationToken = default)
            => Throw ? throw new InvalidOperationException("Fixture authority is temporarily unavailable.") : Task.FromResult(new AssistantPolicyDecision(true, []));
    }

    private sealed class PolicyGate : IAssistantPolicyEvaluator
    {
        private readonly DefaultAssistantPolicyEvaluator inner = new();
        internal bool DenyTool;
        public ValueTask<AssistantPolicyDecision> EvaluateAvailabilityAsync(AssistantPolicy policy, CancellationToken cancellationToken = default) => inner.EvaluateAvailabilityAsync(policy, cancellationToken);
        public ValueTask<AssistantPolicyDecision> EvaluateContextAsync(AssistantPolicy policy, IReadOnlyCollection<AssistantContextAttachment> attachments, CancellationToken cancellationToken = default) => inner.EvaluateContextAsync(policy, attachments, cancellationToken);
        public ValueTask<AssistantPolicyDecision> EvaluateCapabilityAsync(AssistantPolicy policy, string capabilityId, CancellationToken cancellationToken = default)
            => inner.EvaluateCapabilityAsync(DenyTool ? policy with { DeniedCapabilityIds = [ToolName] } : policy, capabilityId, cancellationToken);
    }

    private sealed class EffectTool : IAssistantTool
    {
        internal int Executions;
        internal AssistantEffectReceipt? Receipt;
        internal Action? AfterEffect;
        public AssistantToolDescriptor Descriptor { get; } = new(ToolName, "Declared boundary change", "Apply one owner-observed change", AssistantToolMutability.Mutating,
            AssistantRisk.ReviewRequired, "{\"type\":\"object\"}", [], [])
        { ModuleId = ModuleId, DisclosureSourceId = SourceId, ResultType = "boundary.result", ResultSchemaVersion = "1" };
        public Task<AssistantResult<AssistantToolPreparation>> PrepareAsync(AssistantToolInvocation invocation, CancellationToken cancellationToken = default)
            => Task.FromResult(AssistantResult<AssistantToolPreparation>.Success(AssistantTestToolHelpers.Preparation(invocation, Descriptor) with
            { Target = new(ModuleId, "boundary-resource", "one", "revision-1") }));
        public Task<AssistantResult<AssistantToolResult>> ExecuteAsync(AssistantPreparedToolInvocation invocation, CancellationToken cancellationToken = default)
        {
            Executions++;
            var payload = new AssistantPayload("boundary.result", "1", JsonSerializer.SerializeToElement(new { observed = PrivateOutcome, executions = Executions }));
            Receipt = new(invocation.InvocationId, invocation.Target!, invocation.Target! with { Revision = "revision-2" }, AssistantEffectScope.ServerPersisted, payload);
            AfterEffect?.Invoke();
            return Task.FromResult(AssistantResult<AssistantToolResult>.Success(new(invocation.ToolCallId, ToolName, true, PrivateOutcome, payload) { Receipt = Receipt }));
        }
    }

    private sealed class ScriptedProvider : IAssistantProvider
    {
        private readonly DeterministicAssistantProvider inner = new();
        internal List<AssistantTurnContext> Inputs { get; } = [];
        internal bool EmitPrefix;
        internal string Terminal = "tool-only";
        internal Action? BeforeResultResponse;
        public string ProviderId => inner.ProviderId;
        public Task<AssistantProviderSession> CreateSessionAsync(AssistantSession session, CancellationToken cancellationToken = default) => inner.CreateSessionAsync(session, cancellationToken);
        public Task<AssistantToolApprovalResult> ApproveToolAsync(AssistantProviderToolApprovalRequest request, CancellationToken cancellationToken = default) => inner.ApproveToolAsync(request, cancellationToken);
        public Task<AssistantProviderDiagnostics> GetDiagnosticsAsync(CancellationToken cancellationToken = default) => inner.GetDiagnosticsAsync(cancellationToken);
        public async IAsyncEnumerable<AssistantStreamEvent> ContinueTurnAsync(AssistantTurnContext context, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            Inputs.Add(context);
            await Task.CompletedTask;
            if (Inputs.Count == 1)
            {
                if (EmitPrefix) yield return Event(AssistantStreamEventKind.MessageDelta, content: "Inspecting the declared operation.");
                yield return Event(AssistantStreamEventKind.ToolCallRequested, new AssistantToolCallRequest("provider-call", ToolName, "{}", AssistantRisk.ReviewRequired, true));
            }
            else
            {
                BeforeResultResponse?.Invoke();
                cancellationToken.ThrowIfCancellationRequested();
                if (Terminal == "error") yield return Event(AssistantStreamEventKind.Error, error: new("fixture.provider_failed", "Provider ended without assistant text."));
            }
            yield return Event(AssistantStreamEventKind.Completed);
        }
    }

    private sealed class SdkFactory(SdkSession session) : IGitHubCopilotClientFactory
    { public IGitHubCopilotClient Create(GitHubCopilotClientRequest request) => new SdkClient(session); }
    private sealed class SdkClient(SdkSession session) : IGitHubCopilotClient
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyCollection<string>> ListModelsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<string>>([]);
        public Task<IGitHubCopilotSession> CreateSessionAsync(GitHubCopilotSessionRequest request, CancellationToken cancellationToken) { session.Tools = request.CustomTools ?? []; return Task.FromResult<IGitHubCopilotSession>(session); }
        public Task<IGitHubCopilotSession> ResumeSessionAsync(GitHubCopilotSessionRequest request, CancellationToken cancellationToken) => CreateSessionAsync(request, cancellationToken);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class SdkSession : IGitHubCopilotSession
    {
        internal IReadOnlyCollection<AIFunction> Tools = [];
        internal int Turns;
        internal bool CallbackAttempted, CancellationObserved, Aborted;
        internal string? Returned;
        internal Exception? CallbackError;
        public string SessionId => "sdk-boundary-session";
        public string? WorkspacePath => null;
        public async IAsyncEnumerable<GitHubCopilotStreamEvent> SendAsync(string prompt, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            Turns++;
            using var registration = cancellationToken.Register(() => CancellationObserved = true);
            yield return new(GitHubCopilotStreamEventKind.Started);
            var tool = Assert.Single(Tools);
            CallbackAttempted = true;
            try { Returned = JsonSerializer.Serialize(await tool.InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?>()), cancellationToken)); }
            catch (Exception error) { CallbackError = error; }
            cancellationToken.ThrowIfCancellationRequested();
            yield return new(GitHubCopilotStreamEventKind.Completed);
        }
        public Task AbortAsync(CancellationToken cancellationToken) { Aborted = true; return Task.CompletedTask; }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static AssistantStreamEvent Event(AssistantStreamEventKind kind, object? payload = null, string? content = null, AssistantError? error = null)
        => new(Guid.NewGuid().ToString("N"), kind, content, null, error, DateTimeOffset.UtcNow, Payload: payload);
}
