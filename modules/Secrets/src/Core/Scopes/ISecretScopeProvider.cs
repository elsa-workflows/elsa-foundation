
namespace Elsa.Secrets.Core.Scopes;

/// <summary>Contributes static, advisory scope suggestions for secret metadata.</summary>
public interface ISecretScopeProvider
{
    IEnumerable<SecretScopeDescriptor> GetScopes();
}
