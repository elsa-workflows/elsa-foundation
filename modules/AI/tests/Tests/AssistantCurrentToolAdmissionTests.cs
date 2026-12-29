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
using Elsa.AI.GitHubCopilot;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Elsa.AI.Tests;

public sealed class AssistantCurrentToolAdmissionTests
{
    private const string Module = "current-admission.module";
    private const string SourceId = "current-admission.source";
    private const string ReadName = "current_admission_read";
    private const string WriteName = "current_admission_write";
    private const string ReadScope = "current-admission/read";
    private const string EditScope = "current-admission/edit";
    private const string ForbiddenOutcome = "MUTATION_OUTCOME_MUST_NOT_EXIST_AFTER_ADMISSION_CHANGES";
    private static readonly AssistantResourceTarget Original = new(Module, "owned-resource", "original-resource", "revision-1");
    private static readonly AssistantResourceTarget Other = new(Module, "owned-resource", "other-resource", "revision-2");
    private static readonly AssistantResourceTarget Section = new(Module, "owned-section", "authorized-section", "section-revision");

    [Theory]
    [InlineData("copilot")]
    [InlineData("host-steps")]
    [InlineData("host-batch")]
    public async Task A_later_call_cannot_use_an_edit_scope_removed_by_the_post_read_projection(string path)
    {
        using var fixture = new Fixture(path, retainEdit: false, changeTarget: false);

        var events = await fixture.Run();

        Assert.Equal(1, fixture.Read.Executions);
        Assert.True(fixture.Source.PostReadProjections > 0);
        Assert.Equal(0, fixture.Write.Preparations);
        Assert.Equal(0, fixture.Write.Executions);
        Assert.Empty(fixture.Write.PreparedTargets);
        Assert.Equal("original-value", fixture.Resource.Values[Original.ResourceId!]);
        Assert.Equal("other-original-value", fixture.Resource.Values[Other.ResourceId!]);
        AssertNoMutationResult(events);
        fixture.AssertSecondCallDenied(events, "assistant.tool.not_admitted");
    }

    [Theory]
    [InlineData("copilot")]
    [InlineData("host-steps")]
    [InlineData("host-batch")]
    public async Task A_later_call_cannot_silently_follow_a_changed_resource_target_or_revision(string path)
    {
        using var fixture = new Fixture(path, retainEdit: true, changeTarget: true);

        var events = await fixture.Run();

        Assert.Equal(1, fixture.Read.Executions);
        Assert.True(fixture.Source.PostReadProjections > 0);
        Assert.Equal(0, fixture.Write.Preparations);
        Assert.Equal(0, fixture.Write.Executions);
        Assert.Empty(fixture.Write.PreparedTargets);
        Assert.Equal("original-value", fixture.Resource.Values[Original.ResourceId!]);
        Assert.Equal("other-original-value", fixture.Resource.Values[Other.ResourceId!]);
        AssertNoMutationResult(events);
        fixture.AssertSecondCallDenied(events, "assistant.tool.context_changed");
    }

    [Theory]
    [InlineData("copilot")]
    [InlineData("host-steps")]
    [InlineData("host-batch")]
    public async Task Retaining_the_edit_scope_and_original_target_reaches_the_second_operation_once(string path)
    {
        using var fixture = new Fixture(path, retainEdit: true, changeTarget: false);

        var events = await fixture.Run();

        Assert.Equal(1, fixture.Read.Executions);
        Assert.True(fixture.Source.PostReadProjections > 0);
        Assert.Equal(1, fixture.Write.Preparations);
        Assert.Equal(1, fixture.Write.Executions);
        Assert.Equal(Original, Assert.Single(fixture.Write.PreparedTargets));
        Assert.Equal("changed-value", fixture.Resource.Values[Original.ResourceId!]);
        Assert.Equal("other-original-value", fixture.Resource.Values[Other.ResourceId!]);
        Assert.Contains(events, item => item.Payload is AssistantToolResult { ToolName: WriteName, Succeeded: true, Receipt: not null });
        Assert.DoesNotContain(events, item => item.Error is not null);
        fixture.AssertSecondCallAttempted();
    }

    [Theory]
    [InlineData("copilot")]
    [InlineData("host-steps")]
    [InlineData("host-batch")]
    public async Task Adding_an_authorized_section_does_not_retarget_an_explicit_write_to_the_original_resource(string path)
    {
        using var fixture = new Fixture(path, retainEdit: true, changeTarget: false, addAuthorizedSection: true);

        var events = await fixture.Run();

        Assert.Equal(1, fixture.Read.Executions);
        Assert.True(fixture.Source.ExpandedProjections > 0);
        Assert.Equal(1, fixture.Write.Preparations);
        Assert.Equal(1, fixture.Write.Executions);
        Assert.Equal(Original, Assert.Single(fixture.Write.PreparedTargets));
        Assert.Equal("changed-value", fixture.Resource.Values[Original.ResourceId!]);
        Assert.Equal("other-original-value", fixture.Resource.Values[Other.ResourceId!]);
        Assert.Contains(events, item => item.Payload is AssistantToolResult { ToolName: WriteName, Succeeded: true, Receipt: not null });
        Assert.DoesNotContain(events, item => item.Error is not null);
        fixture.AssertSecondCallAttempted();
    }

    private static void AssertNoMutationResult(IEnumerable<AssistantStreamEvent> events)
    {
        Assert.DoesNotContain(events, item => item.Payload is AssistantToolResult { ToolName: WriteName, Succeeded: true });
        Assert.DoesNotContain(events, item => item.Payload is AssistantToolResult { Receipt: not null });
        Assert.DoesNotContain(events, item => item.Payload is AssistantActionProposal);
        Assert.DoesNotContain(ForbiddenOutcome, JsonSerializer.Serialize(events));
    }

    private sealed class Fixture : IDisposable
    {
        private readonly ServiceProvider root;
        private readonly IServiceScope scope;
        private readonly bool copilot;
        internal Resource Resource { get; } = new();
        internal ReadTool Read { get; }
        internal WriteTool Write { get; }
        internal ProjectionSource Source { get; }
        internal SequenceProvider Provider { get; }
        internal SdkSession Sdk { get; } = new();

        internal Fixture(string path, bool retainEdit, bool changeTarget, bool addAuthorizedSection = false)
        {
            copilot = path == "copilot";
            Read = new(Resource);
            Write = new(Resource);
            Source = new(Resource, retainEdit, changeTarget, addAuthorizedSection);
            Provider = new(path == "host-batch", addAuthorizedSection);
            Sdk.ExplicitTarget = addAuthorizedSection;
            root = AssistantTestServices.Create(services =>
            {
                services.AddSingleton<IAssistantTool>(Read);
                services.AddSingleton<IAssistantTool>(Write);
                services.AddScoped<IAssistantContextProvider>(_ => Source);
                // Permissions deliberately remain allowed for both tools and both resources.
                // A current scope/target admission check must be the cause of refusal.
                services.Replace(ServiceDescriptor.Scoped<IAssistantToolAuthorizer>(_ => new PermissiveAuthority()));
                if (copilot)
                    services.AddScoped<IAssistantProvider>(provider => new AssistantGitHubCopilotProvider(new SdkFactory(Sdk),
                        Options.Create(new AssistantGitHubCopilotOptions { Enabled = true, RuntimeUrl = "http://127.0.0.1:1",
                            UseLoggedInUser = false, GitHubTokenEnvironmentVariable = string.Empty }),
                        provider.GetRequiredService<IAssistantToolInvoker>(), NullLogger<AssistantGitHubCopilotProvider>.Instance));
                else services.AddSingleton<IAssistantProvider>(Provider);
            });
            scope = root.CreateScope();
        }

        internal async Task<List<AssistantStreamEvent>> Run()
        {
            var sessions = scope.ServiceProvider.GetRequiredService<IAssistantSessionService>();
            var policy = AssistantPolicy.Default with { AutonomyMode = AssistantAutonomyMode.FullAuto };
            var session = await sessions.CreateAsync(new("tenant", "actor", "conversation",
                copilot ? AssistantGitHubCopilotProvider.Id : Provider.ProviderId, "build", null, policy, new Dictionary<string, string>()));
            var context = await scope.ServiceProvider.GetRequiredService<IAssistantContextCollector>().CollectAsync(policy,
                new(session.Id, "*", new Dictionary<string, string>()));
            Assert.True(context.Succeeded, context.Error?.Message);
            var attachments = context.Value!.Attachments;
            await sessions.AddMessageAsync(session.Id, new(AssistantMessageRole.User, "Read, then change the originally selected resource.",
                AssistantMessageStatus.Pending, null, attachments.Select(item => item.Id).ToArray(), attachments));
            using var cancellation = new CancellationTokenSource();
            try { return await Collect(session.Id, cancellation.Token).WaitAsync(TimeSpan.FromSeconds(5)); }
            finally { cancellation.Cancel(); }
        }

        private async Task<List<AssistantStreamEvent>> Collect(string sessionId, CancellationToken token)
        {
            var events = new List<AssistantStreamEvent>();
            await foreach (var item in scope.ServiceProvider.GetRequiredService<IAssistantStreamingService>().StreamAsync(sessionId, token))
                events.Add(item);
            return events;
        }

        internal void AssertSecondCallAttempted()
        {
            if (copilot)
            {
                Assert.Equal(new[] { ReadName, WriteName }, Sdk.Attempted);
                Assert.Contains(WriteName, Sdk.CapturedTools);
            }
            else Assert.Equal(new[] { ReadName, WriteName }, Provider.Attempted);
        }

        internal void AssertSecondCallDenied(IEnumerable<AssistantStreamEvent> events, string code)
        {
            AssertSecondCallAttempted();
            if (copilot)
            {
                var returned = JsonSerializer.SerializeToElement(Sdk.WriteReturn, new JsonSerializerOptions(JsonSerializerDefaults.Web));
                Assert.Equal("denied", returned.GetProperty("status").GetString());
                Assert.False(returned.GetProperty("executed").GetBoolean());
                Assert.Equal(code, returned.GetProperty("error").GetProperty("code").GetString());
            }
            else
            {
                var denial = Assert.IsType<AssistantToolResult>(Assert.Single(events,
                    item => item.Kind == AssistantStreamEventKind.ContributedResult && item.Payload is AssistantToolResult { ToolName: WriteName }).Payload);
                Assert.False(denial.Succeeded);
                if (code == "assistant.tool.not_admitted") Assert.Contains("not admitted", denial.Content, StringComparison.OrdinalIgnoreCase);
                else
                {
                    Assert.Contains("context", denial.Content, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("changed", denial.Content, StringComparison.OrdinalIgnoreCase);
                }
            }
        }

        public void Dispose() { scope.Dispose(); root.Dispose(); }
    }

    private sealed class Resource
    {
        internal int Reads;
        internal Dictionary<string, string> Values { get; } = new()
        { [Original.ResourceId!] = "original-value", [Other.ResourceId!] = "other-original-value" };
    }

    private sealed class ProjectionSource(Resource resource, bool retainEdit, bool changeTarget, bool addAuthorizedSection) : IAssistantContextProvider
    {
        internal int PostReadProjections;
        internal int ExpandedProjections;
        public AssistantContextProviderDescriptor Descriptor { get; } = new(SourceId, Module, "*", ["scope.resource"], ["1"], ["owned-resource", "owned-section"]);
        public ValueTask<AssistantContextContribution> CollectAsync(AssistantContextRequest request, CancellationToken cancellationToken = default)
            => ValueTask.FromResult(new AssistantContextContribution([Attachment(Original, [ReadScope, EditScope])], []));
        public ValueTask<AssistantContextContribution> AdmitDisclosureAsync(AssistantContextDisclosureRequest request, CancellationToken cancellationToken = default)
        {
            if (request.IsHistorical) return ValueTask.FromResult(new AssistantContextContribution(request.Context, []));
            if (request.IsReceiptContinuation) return ValueTask.FromResult(new AssistantContextContribution([], []));
            var afterRead = resource.Reads > 0;
            if (afterRead) PostReadProjections++;
            IReadOnlyCollection<string> scopes = afterRead && !retainEdit ? [ReadScope] : [ReadScope, EditScope];
            if (afterRead && addAuthorizedSection)
            {
                ExpandedProjections++;
                return ValueTask.FromResult(new AssistantContextContribution(
                    [Attachment(Original, scopes), Attachment(Section, scopes) with { Id = "authorized-section" }], []));
            }
            return ValueTask.FromResult(new AssistantContextContribution([Attachment(afterRead && changeTarget ? Other : Original, scopes)], []));
        }
        private static AssistantContextAttachment Attachment(AssistantResourceTarget target, IReadOnlyCollection<string> scopes)
            => new("current-resource", Module, target.ResourceId, "Selected resource", "scope.resource", AssistantContextSensitivity.Internal,
                "selection", "Bounded selected-resource data", AssistantJsonData.From(new { target.ResourceId, target.Revision }), new Dictionary<string, string>())
            { ModuleId = Module, Target = target, AssistantScopes = scopes };
    }

    private sealed class PermissiveAuthority : IAssistantToolAuthorizer
    {
        public Task<AssistantPolicyDecision> AuthorizeAsync(AssistantToolDescriptor tool, string actorId, string tenantId,
            AssistantResourceTarget? target, CancellationToken cancellationToken = default) => Task.FromResult(new AssistantPolicyDecision(true, []));
    }

    private sealed class ReadTool(Resource resource) : IAssistantTool
    {
        internal int Executions;
        public AssistantToolDescriptor Descriptor { get; } = DescriptorFor(ReadName, AssistantToolMutability.ReadOnly, ReadScope);
        public Task<AssistantResult<AssistantToolPreparation>> PrepareAsync(AssistantToolInvocation invocation, CancellationToken cancellationToken = default)
            => Task.FromResult(AssistantResult<AssistantToolPreparation>.Success(AssistantTestToolHelpers.Preparation(invocation, Descriptor) with { Target = Original }));
        public Task<AssistantResult<AssistantToolResult>> ExecuteAsync(AssistantPreparedToolInvocation invocation, CancellationToken cancellationToken = default)
        {
            Executions++; resource.Reads++;
            return Task.FromResult(AssistantResult<AssistantToolResult>.Success(new(invocation.ToolCallId, ReadName, true, "Read completed without changing either resource.",
                new("scope.result", "1", JsonSerializer.SerializeToElement(new { value = resource.Values[Original.ResourceId!] })))));
        }
    }

    private sealed class WriteTool(Resource resource) : IAssistantTool
    {
        internal int Preparations, Executions;
        internal List<AssistantResourceTarget> PreparedTargets { get; } = [];
        public AssistantToolDescriptor Descriptor { get; } = DescriptorFor(WriteName, AssistantToolMutability.Mutating, EditScope);
        public Task<AssistantResult<AssistantToolPreparation>> PrepareAsync(AssistantToolInvocation invocation, CancellationToken cancellationToken = default)
        {
            Preparations++;
            invocation.Arguments.TryGetValue("resourceId", out var resourceId);
            var target = Assert.Single(invocation.Context, item => item.ModuleId == Module && item.Target is not null
                && (resourceId is null || item.Target.ResourceId == resourceId.ToString())).Target!;
            PreparedTargets.Add(target);
            return Task.FromResult(AssistantResult<AssistantToolPreparation>.Success(AssistantTestToolHelpers.Preparation(invocation, Descriptor) with { Target = target }));
        }
        public Task<AssistantResult<AssistantToolResult>> ExecuteAsync(AssistantPreparedToolInvocation invocation, CancellationToken cancellationToken = default)
        {
            Executions++;
            var target = invocation.Target!;
            resource.Values[target.ResourceId!] = "changed-value";
            var payload = new AssistantPayload("scope.result", "1", JsonSerializer.SerializeToElement(new { value = "changed-value" }));
            return Task.FromResult(AssistantResult<AssistantToolResult>.Success(new(invocation.ToolCallId, WriteName, true, ForbiddenOutcome, payload)
            { Receipt = new(invocation.InvocationId, target, target with { Revision = "effect-revision" }, AssistantEffectScope.ServerPersisted, payload) }));
        }
    }

    private static AssistantToolDescriptor DescriptorFor(string name, AssistantToolMutability mutability, string scope)
        => new(name, name, "Exercise current module tool admission.", mutability,
            mutability == AssistantToolMutability.ReadOnly ? AssistantRisk.ReadOnly : AssistantRisk.ReviewRequired, "{\"type\":\"object\"}", [], [scope])
        { ModuleId = Module, DisclosureSourceId = SourceId, ResultType = "scope.result", ResultSchemaVersion = "1" };

    private sealed class SequenceProvider(bool batch, bool explicitTarget) : IAssistantProvider
    {
        private readonly DeterministicAssistantProvider inner = new();
        internal List<string> Attempted { get; } = [];
        public string ProviderId => inner.ProviderId;
        public Task<AssistantProviderSession> CreateSessionAsync(AssistantSession session, CancellationToken cancellationToken = default) => inner.CreateSessionAsync(session, cancellationToken);
        public Task<AssistantToolApprovalResult> ApproveToolAsync(AssistantProviderToolApprovalRequest request, CancellationToken cancellationToken = default) => inner.ApproveToolAsync(request, cancellationToken);
        public Task<AssistantProviderDiagnostics> GetDiagnosticsAsync(CancellationToken cancellationToken = default) => inner.GetDiagnosticsAsync(cancellationToken);
        public async IAsyncEnumerable<AssistantStreamEvent> ContinueTurnAsync(AssistantTurnContext context, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            if (context.StepIndex == 0)
            {
                Attempted.Add(ReadName); yield return Call("host-read", ReadName, AssistantRisk.ReadOnly);
                if (batch) { Attempted.Add(WriteName); yield return Call("host-write", WriteName, AssistantRisk.ReviewRequired); }
            }
            else if (!batch && context.StepIndex == 1)
            {
                Attempted.Add(WriteName); yield return Call("host-write", WriteName, AssistantRisk.ReviewRequired);
            }
            yield return new(Guid.NewGuid().ToString("N"), AssistantStreamEventKind.Completed, null, null, null, DateTimeOffset.UtcNow);
        }
        private AssistantStreamEvent Call(string id, string name, AssistantRisk risk)
            => new(Guid.NewGuid().ToString("N"), AssistantStreamEventKind.ToolCallRequested, null, id, null, DateTimeOffset.UtcNow,
                Payload: new AssistantToolCallRequest(id, name, explicitTarget && name == WriteName
                    ? JsonSerializer.Serialize(new { resourceId = Original.ResourceId }) : "{}", risk, false));
    }

    private sealed class SdkFactory(SdkSession session) : IGitHubCopilotClientFactory
    { public IGitHubCopilotClient Create(GitHubCopilotClientRequest request) => new SdkClient(session); }
    private sealed class SdkClient(SdkSession session) : IGitHubCopilotClient
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task PingAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task<IReadOnlyCollection<string>> ListModelsAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<string>>([]);
        public Task<IGitHubCopilotSession> CreateSessionAsync(GitHubCopilotSessionRequest request, CancellationToken cancellationToken)
        { session.Tools = request.CustomTools ?? []; return Task.FromResult<IGitHubCopilotSession>(session); }
        public Task<IGitHubCopilotSession> ResumeSessionAsync(GitHubCopilotSessionRequest request, CancellationToken cancellationToken) => CreateSessionAsync(request, cancellationToken);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
    private sealed class SdkSession : IGitHubCopilotSession
    {
        internal IReadOnlyCollection<AIFunction> Tools = [];
        internal List<string> Attempted { get; } = [];
        internal List<string> CapturedTools { get; } = [];
        internal object? WriteReturn;
        internal bool ExplicitTarget;
        public string SessionId => "current-admission-sdk-session";
        public string? WorkspacePath => null;
        public async IAsyncEnumerable<GitHubCopilotStreamEvent> SendAsync(string prompt, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            var captured = Tools.ToArray();
            CapturedTools.AddRange(captured.Select(tool => tool.Name));
            yield return new(GitHubCopilotStreamEventKind.Started);
            Attempted.Add(ReadName);
            await Assert.Single(captured, tool => tool.Name == ReadName).InvokeAsync(new AIFunctionArguments(new Dictionary<string, object?>()), cancellationToken);
            Attempted.Add(WriteName);
            var writeArguments = new Dictionary<string, object?>();
            if (ExplicitTarget) writeArguments["resourceId"] = Original.ResourceId;
            WriteReturn = await Assert.Single(captured, tool => tool.Name == WriteName).InvokeAsync(new AIFunctionArguments(writeArguments), cancellationToken);
            yield return new(GitHubCopilotStreamEventKind.Completed);
        }
        public Task AbortAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
