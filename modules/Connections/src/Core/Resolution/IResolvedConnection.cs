using Elsa.Connections.Core.Credentials;
using Elsa.Connections.Core.Types;

namespace Elsa.Connections.Core.Resolution;

/// <summary>
/// The short-lived runtime object an activity receives: typed, disposable, with redacting
/// <see cref="object.ToString"/>. Preferred access is through a type-specific authenticator;
/// <see cref="GetSensitiveAsync"/> is the greppable escape hatch.
/// </summary>
public interface IResolvedConnection : IAsyncDisposable
{
    string TenantId { get; }
    string Name { get; }
    string TypeName { get; }
    string AuthScheme { get; }
    string Owner { get; }
    string Status { get; }
    /// <summary>
    /// The metadata revision resolved with this settings snapshot. Zero means the implementation
    /// does not expose a revision; consumers requiring revision-bound access must refuse that profile.
    /// </summary>
    int Version => 0;
    /// <summary>Opaque creation identity. Null means unknown; version-bound consumers must refuse that profile.</summary>
    string? IncarnationId => null;
    IReadOnlyDictionary<string, string> Settings { get; }
    AllowedHostsPolicy Hosts { get; }

    /// <summary>
    /// Describes the credential of a field without reading it. Refuses, with a <see cref="ConnectionUnavailableException"/>,
    /// a credential that the settings of the host don't allow for this connection. A scheme that keeps a token it got
    /// with the credential calls this before each use of that token.
    /// </summary>
    CredentialBinding DescribeCredential(string fieldName);

    ValueTask<SensitiveValue> GetSensitiveAsync(string fieldName, CancellationToken cancellationToken = default);
}
