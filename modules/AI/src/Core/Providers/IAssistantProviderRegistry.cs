
namespace Elsa.AI.Core.Providers;

public interface IAssistantProviderRegistry
{
    /// <summary>The single active assistant provider, or null when no harness is enabled.</summary>
    IAssistantProvider? Active { get; }
}
