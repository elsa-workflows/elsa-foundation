
namespace Elsa.Weaver.Core.Tools;

/// <summary>Catalog of registered tools.</summary>
public interface IWeaverToolRegistry
{
    Task<IReadOnlyCollection<IWeaverTool>> ListAsync(CancellationToken cancellationToken = default);

    Task<IWeaverTool?> FindAsync(string toolName, CancellationToken cancellationToken = default);
}
