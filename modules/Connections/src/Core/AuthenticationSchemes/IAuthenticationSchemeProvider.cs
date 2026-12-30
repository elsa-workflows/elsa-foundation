using Elsa.Connections.Core.Credentials;

namespace Elsa.Connections.Core.AuthenticationSchemes;

/// <summary>
/// An open authentication-scheme plugin. Core never hard-codes a scheme list; connector packages
/// contribute OAuth, SigV4, mTLS, HMAC, or a custom handshake by registering another implementation.
/// </summary>
public interface IAuthenticationSchemeProvider
{
    AuthSchemeDescriptor Descriptor { get; }

    /// <summary>
    /// Optional check before a connection with this scheme is saved. Schemes that persist grants
    /// use it to refuse a read-only store early.
    /// </summary>
    ValueTask ValidateAsync(string tenantId, CancellationToken cancellationToken = default) =>
        ValueTask.CompletedTask;

    /// <summary>
    /// Everywhere this scheme sends the credential in <paramref name="fieldName"/>. By default, these are the destinations
    /// of the connection's requests. A scheme that sends a credential elsewhere, such as to a token endpoint, must say so
    /// here: a named credential goes only where the host's settings allow it.
    /// </summary>
    CredentialDestinations DestinationsOf(string fieldName, IReadOnlyDictionary<string, string> settings, CredentialDestinations requests) =>
        requests;
}
