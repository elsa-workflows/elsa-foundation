
namespace Elsa.AI.Core.Tools;

/// <summary>Catalog of registered tools.</summary>
public interface IAssistantToolRegistry
{
    Task<IReadOnlyCollection<IAssistantTool>> ListAsync(CancellationToken cancellationToken = default);

    Task<IAssistantTool?> FindAsync(string toolName, CancellationToken cancellationToken = default);
}
