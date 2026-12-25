
namespace Elsa.Weaver.Core.Providers;

public interface IWeaverProviderRegistry
{
    /// <summary>The single active Weaver provider, or null when no harness is enabled.</summary>
    IWeaverProvider? Active { get; }
}
