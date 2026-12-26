using System.Text.Json;
using Elsa.AI.Core;
using Elsa.Events.Core.Contracts;
using Elsa.AI.Core.Contributions;
using Elsa.AI.Core.Policy;
using Elsa.AI.Core.Tools;

namespace Elsa.AI.Tests;

internal sealed class EchoTool : IAssistantTool
{
    public AssistantToolDescriptor Descriptor { get; } = new(DeterministicAssistantProvider.ReadOnlyToolName, "Echo", "Echoes text.",
        AssistantToolMutability.ReadOnly, AssistantRisk.ReadOnly, """{"type":"object","properties":{"text":{"type":"string"}}}""", [], [])
    { ModuleId = "test.module", DisclosureSourceId = AssistantTestContextSource.TestModuleSourceId, ResultType = "test.echo", ResultSchemaVersion = "1" };
    public Task<AssistantResult<AssistantToolPreparation>> PrepareAsync(AssistantToolInvocation invocation, CancellationToken cancellationToken = default)
        => Task.FromResult(AssistantResult<AssistantToolPreparation>.Success(AssistantTestToolHelpers.Preparation(invocation, Descriptor)));
    public Task<AssistantResult<AssistantToolResult>> ExecuteAsync(AssistantPreparedToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var text = invocation.Arguments.TryGetProperty("text", out var value) ? value.ToString() : string.Empty;
        return Task.FromResult(AssistantResult<AssistantToolResult>.Success(new(invocation.ToolCallId, Descriptor.Name, true, $"echo:{text}",
            new("test.echo", "1", JsonSerializer.SerializeToElement(new { text })))));
    }
}

internal sealed class ApplyChangeTool : IAssistantTool
{
    public int Invocations { get; private set; }
    public AssistantToolDescriptor Descriptor { get; } = new(DeterministicAssistantProvider.MutatingToolName, "Apply change", "Applies a test resource change.",
        AssistantToolMutability.Mutating, AssistantRisk.ReviewRequired, """{"type":"object","properties":{"change":{"type":"string"}}}""", [], [])
    { ModuleId = "test.module", DisclosureSourceId = AssistantTestContextSource.TestModuleSourceId, ResultType = "test.change", ResultSchemaVersion = "1" };
    public Task<AssistantResult<AssistantToolPreparation>> PrepareAsync(AssistantToolInvocation invocation, CancellationToken cancellationToken = default)
        => Task.FromResult(AssistantResult<AssistantToolPreparation>.Success(AssistantTestToolHelpers.Preparation(invocation, Descriptor) with
        { Target = new("test.module", "test.resource", "resource-1", "revision-1") }));
    public Task<AssistantResult<AssistantToolResult>> ExecuteAsync(AssistantPreparedToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        Invocations++;
        var data = new AssistantPayload("test.change", "1", JsonSerializer.SerializeToElement(new { invocations = Invocations }));
        return Task.FromResult(AssistantResult<AssistantToolResult>.Success(new(invocation.ToolCallId, Descriptor.Name, true, "applied", data)
        { Receipt = new(invocation.InvocationId, invocation.Target!, invocation.Target! with { Revision = $"revision-{Invocations + 1}" }, AssistantEffectScope.ServerPersisted, data) }));
    }
}

internal sealed class ThrowingTool : IAssistantTool
{
    public AssistantToolDescriptor Descriptor { get; } = new("boom", "Boom", "Always throws.", AssistantToolMutability.ReadOnly, AssistantRisk.ReadOnly, "{}", [], [])
    { ModuleId = "test.module", DisclosureSourceId = AssistantTestContextSource.TestModuleSourceId };
    public Task<AssistantResult<AssistantToolPreparation>> PrepareAsync(AssistantToolInvocation invocation, CancellationToken cancellationToken = default)
        => Task.FromResult(AssistantResult<AssistantToolPreparation>.Success(AssistantTestToolHelpers.Preparation(invocation, Descriptor)));
    public Task<AssistantResult<AssistantToolResult>> ExecuteAsync(AssistantPreparedToolInvocation invocation, CancellationToken cancellationToken = default)
        => throw new InvalidOperationException("tool exploded");
}

internal static class AssistantTestToolHelpers
{
    public static AssistantToolInvocation Invocation(string toolName, string sessionId = "session-1")
        => new($"{toolName}-call", toolName, sessionId, "actor-1", new Dictionary<string, object?> { ["text"] = "hi" }, [])
        { TenantId = "tenant-1", TurnId = "turn-1" };

    public static AssistantToolPreparation Preparation(AssistantToolInvocation invocation, AssistantToolDescriptor descriptor) =>
        new(null, JsonSerializer.SerializeToElement(invocation.Arguments), descriptor.Risk,
            new("test.preview", "1", JsonSerializer.SerializeToElement(new { tool = descriptor.Name })), RequiresApproval: false);

    public static AssistantPreparedToolInvocation Prepared(AssistantToolInvocation invocation, AssistantToolDescriptor descriptor, AssistantToolPreparation preparation) =>
        new("invocation-1", invocation.SessionId, invocation.TurnId, invocation.ToolCallId, descriptor.Name, descriptor.ContractVersion,
            descriptor.ModuleId, invocation.ActorId, invocation.TenantId, preparation.Target, preparation.Arguments, "test-digest", preparation.Risk,
            preparation.Preview, descriptor.ExecutionLocation, preparation.RequiresApproval, preparation.Client, DateTimeOffset.UtcNow.AddMinutes(5))
        { DisclosureSourceId = descriptor.DisclosureSourceId };
}

internal sealed class AssistantTestToolsPublisher(params IAssistantTool[] tools) : IInlineEventPublisher
{
    public Task Publish(IEvent @event, CancellationToken cancellationToken = default)
    {
        if (@event is AssistantToolsCollecting collecting)
            foreach (var tool in tools) collecting.Tools.Add(tool);
        return Task.CompletedTask;
    }
}

internal sealed class AssistantTestToolInvoker(Func<AssistantToolInvocation, AssistantPolicy, Task<AssistantToolDispatch>>? dispatch = null) : IAssistantToolInvoker
{
    public Task<AssistantToolDispatch> DispatchAsync(AssistantToolInvocation invocation, AssistantPolicy policy, CancellationToken cancellationToken = default)
        => dispatch?.Invoke(invocation, policy) ?? Task.FromResult(AssistantToolDispatch.Denied(new("test.not_configured", "No tool response configured.")));
}
