using System.Text.Json;
using Elsa.AI.Core.Context;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Proposals;
using Elsa.AI.Core.Providers;
using Microsoft.Extensions.AI;

namespace Elsa.AI.Core.Tools;

/// <summary>
/// The context an <see cref="IAssistantTool"/> needs to run when invoked as a Microsoft.Extensions.AI
/// <see cref="AIFunction"/> — used both when a harness (e.g. GitHub Copilot) auto-invokes our tools and
/// when a model provider drives function-calling itself.
/// </summary>
public sealed record AssistantToolAIFunctionContext(
    string SessionId,
    string ActorId,
    IReadOnlyCollection<AssistantContextAttachment> Context,
    AssistantPolicy Policy,
    IAssistantToolInvoker Invoker,
    Action<AssistantActionProposal>? OnProposal = null)
{
    public string TenantId { get; init; } = string.Empty;
    public string TurnId { get; init; } = string.Empty;
    public AssistantClientBinding? Client { get; init; }
    public bool AllowMutations { get; init; } = true;
    public Action<AssistantToolResult>? OnResult { get; init; }
}

/// <summary>Projects <see cref="IAssistantTool"/>s to MEAI <see cref="AIFunction"/>s — the shared tool currency across providers.</summary>
public static class AssistantToolAIFunctions
{
    private static readonly JsonElement EmptyObjectSchema = JsonDocument.Parse("""{"type":"object"}""").RootElement.Clone();

    public static AIFunction Create(IAssistantTool tool, AssistantToolAIFunctionContext context)
        => new AssistantToolAIFunction(tool.Descriptor, context);

    public static IReadOnlyList<AIFunction> CreateAll(IEnumerable<IAssistantTool> tools, AssistantToolAIFunctionContext context)
        => tools.Select(tool => Create(tool, context)).ToList();

    /// <summary>
    /// Projects tool descriptors to <b>declaration-only</b> <see cref="AIFunction"/>s — Name/Description/JsonSchema
    /// with no executable body. Used by orchestrator-driven providers (e.g. the Anthropic provider) that advertise
    /// tools so the model emits <c>FunctionCallContent</c>, while the host orchestrator owns dispatch through the
    /// policy-aware invoker. Invoking one directly is a contract violation and throws.
    /// </summary>
    public static IReadOnlyList<AIFunction> CreateDeclarations(IEnumerable<AssistantToolDescriptor> descriptors)
        => descriptors.Select(descriptor => (AIFunction)new AssistantToolDeclarationAIFunction(descriptor)).ToList();

    internal static JsonElement ParseSchema(string? schema)
    {
        if (string.IsNullOrWhiteSpace(schema))
            return EmptyObjectSchema;

        try
        {
            return JsonDocument.Parse(schema).RootElement.Clone();
        }
        catch (JsonException)
        {
            return EmptyObjectSchema;
        }
    }
}

internal sealed class AssistantToolAIFunction(AssistantToolDescriptor descriptor, AssistantToolAIFunctionContext context) : AIFunction
{
    public override string Name => descriptor.Name;

    public override string Description => descriptor.Description;

    public override JsonElement JsonSchema { get; } = AssistantToolAIFunctions.ParseSchema(descriptor.JsonSchema);

    protected override async ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
    {
        if (!context.AllowMutations && descriptor.Mutability == AssistantToolMutability.Mutating)
            return new { status = "denied", executed = false, error = "Mutation tools are unavailable during receipt continuation." };
        var args = arguments.ToDictionary(pair => pair.Key, pair => pair.Value);
        var invocation = new AssistantToolInvocation(AssistantProviderPrimitives.NewId(), descriptor.Name, context.SessionId, context.ActorId, args, context.Context)
        { TenantId = context.TenantId, TurnId = context.TurnId, Client = context.Client };
        var dispatch = await context.Invoker.DispatchAsync(invocation, context.Policy, cancellationToken);

        return dispatch.Outcome switch
        {
            AssistantToolDispatchOutcome.Executed => HandleResult(dispatch.Result),
            AssistantToolDispatchOutcome.ProposalCreated => HandleProposal(dispatch.Proposal!),
            _ => new { status = "denied", executed = false, error = dispatch.Error }
        };
    }

    private object? HandleResult(AssistantToolResult? result)
    {
        if (result is not null) context.OnResult?.Invoke(result);
        return result;
    }

    private object HandleProposal(AssistantActionProposal proposal)
    {
        context.OnProposal?.Invoke(proposal);
        return new { status = "awaiting-approval", executed = false, proposalId = proposal.Id,
            summary = "A reviewable proposal is awaiting human approval. No change has been applied.",
            preview = proposal.PreparedInvocation?.Preview };
    }
}

/// <summary>A tool advertised to a model for function-calling but never executed here — the orchestrator runs it.</summary>
internal sealed class AssistantToolDeclarationAIFunction(AssistantToolDescriptor descriptor) : AIFunction
{
    public override string Name => descriptor.Name;

    public override string Description => descriptor.Description;

    public override JsonElement JsonSchema { get; } = AssistantToolAIFunctions.ParseSchema(descriptor.JsonSchema);

    protected override ValueTask<object?> InvokeCoreAsync(AIFunctionArguments arguments, CancellationToken cancellationToken)
        => throw new NotSupportedException($"Tool '{descriptor.Name}' is declaration-only; the assistant orchestrator dispatches it through the policy-aware invoker.");
}
