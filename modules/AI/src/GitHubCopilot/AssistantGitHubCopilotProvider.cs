using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Elsa.AI.Core.Providers;
using Elsa.AI.Core.Sessions;
using Elsa.AI.Core.Tools;
using Elsa.AI.Core.Turns;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using static Elsa.AI.Core.Providers.AssistantProviderPrimitives;

namespace Elsa.AI.GitHubCopilot;

internal sealed class AssistantGitHubCopilotProvider(
    IGitHubCopilotClientFactory clientFactory,
    IOptions<AssistantGitHubCopilotOptions> options,
    IAssistantToolInvoker toolInvoker,
    ILogger<AssistantGitHubCopilotProvider> logger,
    IAssistantSessionService? sessions = null) : IAssistantProvider, IAssistantHarness
{
    public const string Id = "github-copilot";

    private const string MutationPolicyMessage = "GitHub Copilot SDK tool approval is not exposed directly. Elsa-owned proposal approval is required for mutating operations.";

    /// <summary>The explicit outcome of a resume that fell back to a new SDK conversation for a session with earlier turns.</summary>
    public const string ConversationResetCode = "assistant.provider.github_copilot.conversation_reset";

    private readonly GitHubCopilotErrors _errors = new(options.Value);
    private readonly GitHubCopilotPrompts _prompts = new(options.Value.IncludeSensitiveContextContent);

    public string ProviderId => Id;

    public async Task<AssistantProviderSession> CreateSessionAsync(AssistantSession session, CancellationToken cancellationToken = default)
    {
        var readiness = GitHubCopilotReadiness.Of(options.Value);
        if (!readiness.Available)
            return new AssistantProviderSession(session.Id, ProviderId, BuildMetadata(readiness, []));

        if (string.IsNullOrWhiteSpace(session.TenantId))
            throw new ArgumentException("A trusted tenant is required to create a Copilot session.", nameof(session));

        try
        {
            await using var client = clientFactory.Create(BuildClientRequest(readiness, session.TenantId));
            await client.StartAsync(cancellationToken);
            await using var providerSession = await client.CreateSessionAsync(BuildSessionRequest(session.Id), cancellationToken);
            var metadata = BuildMetadata(readiness, []);
            metadata["sessionId"] = providerSession.SessionId;
            metadata["workspace"] = string.IsNullOrWhiteSpace(providerSession.WorkspacePath) ? "sdk-managed" : "configured";
            return new AssistantProviderSession(session.Id, ProviderId, metadata);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error)
        { throw new InvalidOperationException("GitHub Copilot session creation failed: " + _errors.Redact(error)); }
    }

    // Single-step entry point used when the host orchestrator drives the loop (i.e. when the provider is consumed as
    // a plain IAssistantProvider). Because this provider also implements IAssistantHarness, the orchestrator routes it through
    // RunTurnAsync instead — so for the default wiring this path (and its prompt-based toolCall protocol) is a
    // fallback that is not exercised in production today; it keeps the IAssistantProvider contract whole and tool-aware.
    public IAsyncEnumerable<AssistantStreamEvent> ContinueTurnAsync(AssistantTurnContext context, CancellationToken cancellationToken = default)
        => GitHubCopilotTurnGuard.RunAsync(ContinueTurnCoreAsync(context, cancellationToken), _errors, cancellationToken);

    private async IAsyncEnumerable<AssistantStreamEvent> ContinueTurnCoreAsync(AssistantTurnContext context, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var readiness = GitHubCopilotReadiness.Of(options.Value);
        if (!readiness.Available)
        {
            yield return Error("assistant.provider.github_copilot.unavailable", readiness.Status, 503);
            yield break;
        }

        var owner = sessions is null ? null : await sessions.FindOwnerAsync(context.SessionId, cancellationToken);
        if (owner is null || string.IsNullOrWhiteSpace(owner.TenantId) || string.IsNullOrWhiteSpace(owner.ActorId))
        {
            yield return Error("assistant.provider.github_copilot.session_owner_unavailable",
                "The trusted conversation owner is unavailable. Start a current supported conversation.", 503);
            yield break;
        }
        await using var client = clientFactory.Create(BuildClientRequest(readiness, owner.TenantId));
        var (session, notice) = await OpenConversationAsync(client, BuildSessionRequest(context.SessionId), context.History, cancellationToken);
        if (notice is not null)
            yield return notice;
        if (session is null)
            yield break;

        await using (session)
        {
            var results = new GitHubCopilotStepResults(_errors);
            await foreach (var item in session.SendAsync(_prompts.ForStep(context), cancellationToken))
                yield return results.Map(item, context);
        }
    }

    /// <summary>
    /// Resumes the session's SDK conversation, or else starts a new one. The notice says that a new conversation replaced one
    /// that held earlier turns (FR-021), or, without a session, why none could be opened.
    /// </summary>
    private async Task<(IGitHubCopilotSession? Session, AssistantStreamEvent? Notice)> OpenConversationAsync(IGitHubCopilotClient client,
        GitHubCopilotSessionRequest request, IReadOnlyList<AssistantTurnMessage> history, CancellationToken cancellationToken)
    {
        try
        {
            await client.StartAsync(cancellationToken);
            return (await client.ResumeSessionAsync(request, cancellationToken), null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Never hand the raw exception to the sink: its rendering (message, inner chain, stack)
            // can embed the token. Log the redacted rendering instead (issue #414 item 7).
            logger.LogDebug("Failed to resume GitHub Copilot session {SessionId}; creating a new session: {Error}", request.SessionId, _errors.Redact(ex.ToString()));
        }
        try
        {
            return (await client.CreateSessionAsync(request, cancellationToken), HasPriorConversation(history) ? ConversationReset() : null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return (null, Error("assistant.provider.github_copilot.session_failed", _errors.Redact(ex), 503));
        }
    }

    /// <summary>
    /// Whether a Copilot conversation held earlier turns: an answer precedes the latest prompt. A prompt that failed
    /// before any conversation existed has no answer, so losing it is not a reset.
    /// </summary>
    private static bool HasPriorConversation(IReadOnlyList<AssistantTurnMessage> history)
    {
        var latest = -1;
        for (var index = 0; index < history.Count; index++)
            if (history[index].Role == AssistantMessageRole.User) latest = index;
        for (var index = 0; index < latest; index++)
            if (history[index].Role == AssistantMessageRole.Assistant) return true;
        return false;
    }

    private static AssistantStreamEvent ConversationReset()
    {
        const string label = "GitHub Copilot could not resume this session's earlier conversation. This turn continues in a new Copilot conversation; earlier turns stay in Elsa's transcript.";
        return new(NewId(), AssistantStreamEventKind.Progress, label, null, null, DateTimeOffset.UtcNow, null, new AssistantProviderNotice(ConversationResetCode, label));
    }

    // GitHub Copilot owns its own multi-step agent loop (tools, reasoning, plan, MCP, permissions). When the
    // orchestrator sees this capability it delegates the whole turn here instead of driving the host step loop.
    public AssistantHarnessCapabilities Capabilities =>
        AssistantHarnessCapabilities.Tools
        | AssistantHarnessCapabilities.Reasoning
        | AssistantHarnessCapabilities.Usage
        | AssistantHarnessCapabilities.Plan
        | AssistantHarnessCapabilities.Mcp
        | AssistantHarnessCapabilities.Permissions;

    public IAsyncEnumerable<AssistantStreamEvent> RunTurnAsync(AssistantHarnessTurnRequest request, CancellationToken cancellationToken = default)
        => GitHubCopilotTurnGuard.RunAsync(RunTurnCoreAsync(request, cancellationToken), _errors, cancellationToken);

    private async IAsyncEnumerable<AssistantStreamEvent> RunTurnCoreAsync(AssistantHarnessTurnRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var readiness = GitHubCopilotReadiness.Of(options.Value);
        if (!readiness.Available)
        {
            yield return Error("assistant.provider.github_copilot.unavailable", readiness.Status, 503);
            yield break;
        }

        if (string.IsNullOrWhiteSpace(request.TenantId) || string.IsNullOrWhiteSpace(request.ActorId))
        {
            yield return Error("assistant.provider.github_copilot.session_owner_unavailable",
                "A trusted actor and tenant are required for this conversation.", 503);
            yield break;
        }

        // Elsa tool dispatch supplies semantic outcomes; SDK function completion only describes transport.
        var output = Channel.CreateUnbounded<AssistantStreamEvent>(new UnboundedChannelOptions { SingleReader = true, SingleWriter = false });
        var toolContext = new AssistantToolAIFunctionContext(
            request.SessionId,
            request.ActorId,
            request.Context,
            request.Policy,
            request.ToolInvoker ?? toolInvoker,
            proposal => output.Writer.TryWrite(new AssistantStreamEvent(NewId(), AssistantStreamEventKind.ProposalCreated, null, proposal.Id, null, DateTimeOffset.UtcNow, AssistantResultKind.Proposal, proposal)))
        {
            TenantId = request.TenantId, TurnId = request.TurnId, Client = request.Client, AllowMutations = !request.IsReceiptContinuation
        };
        var aiFunctions = request.Tools.Where(_ => !request.IsReceiptContinuation)
            .Select(tool => AssistantToolAIFunctions.Create(tool, toolContext with
            { Invoker = new ObservingToolInvoker(request.ToolInvoker ?? toolInvoker, tool.Descriptor, output.Writer) })).ToArray();
        var customToolNames = aiFunctions.Select(tool => tool.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);

        await using var client = clientFactory.Create(BuildClientRequest(readiness, request.TenantId));
        var (session, notice) = await OpenConversationAsync(client, BuildSessionRequest(request.SessionId, aiFunctions), request.History, cancellationToken);
        if (notice is not null)
            yield return notice;
        if (session is null)
            yield break;

        await using (session)
        {
            var prompt = request.IsReceiptContinuation
                ? GitHubCopilotPrompts.ForReceiptContinuation(request.PendingToolResults)
                : _prompts.ForHarnessTurn(request.LatestUserMessage?.Content ?? string.Empty, request.Context);
            using var pumpCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var pump = PumpTurnAsync(session, prompt, output.Writer, new GitHubCopilotHarnessEvents(customToolNames, _errors), pumpCancellation.Token);
            try
            {
                await foreach (var item in output.Reader.ReadAllAsync(cancellationToken))
                    yield return item;
                await pump;
            }
            finally
            {
                // A consumer can dispose after a partial event without cancelling its request.
                // Stop and join the owned SDK producer before disposing its session/client.
                await pumpCancellation.CancelAsync();
                await pump;
            }
        }
    }

    private async Task PumpTurnAsync(IGitHubCopilotSession session, string prompt, ChannelWriter<AssistantStreamEvent> writer,
        GitHubCopilotHarnessEvents events, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var raw in session.SendAsync(prompt, cancellationToken))
            {
                var mapped = events.Map(raw);
                if (mapped is not null)
                    writer.TryWrite(mapped);
            }
        }
        catch (OperationCanceledException)
        {
            // Cancellation surfaces to the reader via the linked token; nothing more to emit.
        }
        catch (Exception ex)
        {
            writer.TryWrite(_errors.TurnFailed(ex));
        }
        finally
        {
            writer.TryComplete();
        }
    }

    public Task<AssistantToolApprovalResult> ApproveToolAsync(AssistantProviderToolApprovalRequest request, CancellationToken cancellationToken = default)
        => Task.FromResult(new AssistantToolApprovalResult(false, MutationPolicyMessage));

    public async Task<AssistantProviderDiagnostics> GetDiagnosticsAsync(CancellationToken cancellationToken = default)
    {
        var readiness = GitHubCopilotReadiness.Of(options.Value);
        var models = new List<string>();

        if (readiness.Available)
        {
            try
            {
                await using var client = clientFactory.Create(BuildClientRequest(readiness));
                await client.StartAsync(cancellationToken);
                await client.PingAsync(cancellationToken);
                models.AddRange(await client.ListModelsAsync(cancellationToken));
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                // Redacted rendering, not the raw exception — see OpenConversationAsync (issue #414 item 7).
                logger.LogDebug("GitHub Copilot diagnostics failed: {Error}", _errors.Redact(ex.ToString()));
                readiness = readiness with
                {
                    Available = false,
                    Code = "sdk-unavailable",
                    Status = $"GitHub Copilot SDK call failed: {_errors.Redact(ex)}"
                };
            }
        }

        return new AssistantProviderDiagnostics(
            ProviderId,
            readiness.Available,
            readiness.Status,
            AssistantProviderKind.ProviderSdkBinding,
            [AssistantProviderOperation.Chat, AssistantProviderOperation.Streaming],
            AssistantProviderRiskProfile.ReviewRequired,
            BuildMetadata(readiness, models));
    }

    private GitHubCopilotSessionRequest BuildSessionRequest(string sessionId, IReadOnlyCollection<Microsoft.Extensions.AI.AIFunction>? customTools = null)
    {
        var value = options.Value;
        return new(
            sessionId,
            NormalizeModel(value.Model),
            value.ReasoningEffort,
            value.Streaming,
            value.SystemMessage,
            (customTools ?? []).Select(tool => tool.Name).Where(name => value.AvailableTools.Count == 0 || value.AvailableTools.Contains(name, StringComparer.Ordinal)).ToList(),
            value.ExcludedTools.ToList(),
            customTools);
    }

    private GitHubCopilotClientRequest BuildClientRequest(GitHubCopilotReadiness readiness, string? tenantId = null)
    {
        var value = options.Value;
        return new(
            readiness.GitHubToken,
            value.UseLoggedInUser,
            value.RuntimeUrl,
            value.RuntimeConnectionToken,
            value.BaseDirectory,
            value.WorkingDirectory) { TenantId = tenantId };
    }

    private static string? NormalizeModel(string? model)
        => string.IsNullOrWhiteSpace(model) || string.Equals(model, "auto", StringComparison.OrdinalIgnoreCase)
            ? null
            : model;

    private static Dictionary<string, string> BuildMetadata(GitHubCopilotReadiness readiness, IReadOnlyCollection<string> models)
    {
        var metadata = new Dictionary<string, string>
        {
            ["providerKind"] = AssistantProviderKind.ProviderSdkBinding.ToString(),
            ["statusCode"] = readiness.Code,
            ["authMode"] = readiness.AuthMode,
            ["sdkPackage"] = "GitHub.Copilot.SDK",
            ["sdkVersion"] = typeof(GitHub.Copilot.CopilotClient).Assembly.GetName().Version?.ToString() ?? "unknown",
            ["toolMutationPolicy"] = "elsa-owned-proposals",
            ["toolApproval"] = "installed-custom-callbacks-only"
        };

        if (models.Count > 0)
            metadata["models"] = string.Join(",", models.Take(20));

        return metadata;
    }


}
