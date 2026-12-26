
namespace Elsa.AI.Core.Tools;

/// <summary>A server-side tool the assistant can invoke during a turn.</summary>
public interface IAssistantTool
{
    AssistantToolDescriptor Descriptor { get; }

    Task<AssistantResult<AssistantToolPreparation>> PrepareAsync(AssistantToolInvocation invocation, CancellationToken cancellationToken = default);

    Task<AssistantResult<AssistantToolResult>> ExecuteAsync(AssistantPreparedToolInvocation invocation, CancellationToken cancellationToken = default);
}

/// <summary>Optional completion contract on the same installed tool that prepared a browser operation.</summary>
public interface IAssistantClientTool
{
    Task<AssistantResult<AssistantToolResult>> CompleteAsync(AssistantPreparedToolInvocation invocation,
        AssistantClientAcknowledgement acknowledgement, CancellationToken cancellationToken = default);
}
