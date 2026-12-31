
namespace Elsa.Connections.Core.Credentials;

/// <summary>
/// How a connection field's material is obtained. Enumerable by <see cref="Kind"/>; hosts replace or
/// add kinds (secret store, named credential, managed identity) without changing core.
/// </summary>
public interface IConnectionCredentialSource
{
    string Kind { get; }

    /// <summary>
    /// Refuses, with a <see cref="ConnectionUnavailableException"/>, a request that the settings of the host don't allow.
    /// A source with such limits must implement this: a scheme asks it before using a token that it got with the credential earlier.
    /// </summary>
    void EnsureAllowed(ConnectionCredentialRequest request)
    {
    }

    ValueTask<SensitiveValue> ResolveAsync(ConnectionCredentialRequest request, CancellationToken cancellationToken = default);
}
