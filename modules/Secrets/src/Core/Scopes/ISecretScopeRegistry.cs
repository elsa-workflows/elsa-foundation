
namespace Elsa.Secrets.Core.Scopes;

/// <summary>Lists the host's immutable snapshot of contributed secret scope suggestions.</summary>
public interface ISecretScopeRegistry
{
    IReadOnlyCollection<SecretScopeDescriptor> List();
}
