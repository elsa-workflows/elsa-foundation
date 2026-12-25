
namespace Elsa.Weaver.Core.Tools;

/// <summary>A server-side tool Weaver can invoke during a turn.</summary>
public interface IWeaverTool
{
    WeaverToolDescriptor Descriptor { get; }

    Task<WeaverResult<WeaverToolPreparation>> PrepareAsync(WeaverToolInvocation invocation, CancellationToken cancellationToken = default);

    Task<WeaverResult<WeaverToolResult>> ExecuteAsync(WeaverPreparedToolInvocation invocation, CancellationToken cancellationToken = default);
}

/// <summary>Optional completion contract on the same installed tool that prepared a browser operation.</summary>
public interface IWeaverClientTool
{
    Task<WeaverResult<WeaverToolResult>> CompleteAsync(WeaverPreparedToolInvocation invocation,
        WeaverClientAcknowledgement acknowledgement, CancellationToken cancellationToken = default);
}
