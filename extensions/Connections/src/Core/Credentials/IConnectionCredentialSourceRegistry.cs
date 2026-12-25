
namespace Elsa.Connections.Core.Credentials;

public interface IConnectionCredentialSourceRegistry
{
    IConnectionCredentialSource Get(string kind);
}
