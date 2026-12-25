
namespace Elsa.Connections.Core.NamedCredentials;

/// <summary>Looks up a named credential by the kind declared under <c>Elsa:Credentials:&lt;name&gt;</c>.</summary>
public interface IAccessTokenSourceRegistry
{
    IAccessTokenSource? Find(string kind);

    IReadOnlyList<IAccessTokenSource> List();
}
