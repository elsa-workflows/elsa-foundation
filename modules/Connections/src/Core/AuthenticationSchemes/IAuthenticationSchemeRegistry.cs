
namespace Elsa.Connections.Core.AuthenticationSchemes;

public interface IAuthenticationSchemeRegistry
{
    IAuthenticationSchemeProvider? Find(string name);

    IReadOnlyList<IAuthenticationSchemeProvider> List();
}
