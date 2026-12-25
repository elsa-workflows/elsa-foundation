
namespace Elsa.Connections.Core.NamedCredentials;

/// <summary>
/// BCL-typed named-credential contract. Kinds are pluggable: configuration, a host override, or a
/// cloud-vendor package. No Azure or other vendor type appears here.
/// </summary>
public interface IAccessTokenSource
{
    string Kind { get; }

    ValueTask<AccessToken> GetTokenAsync(AccessTokenRequest request, CancellationToken cancellationToken = default);
}
