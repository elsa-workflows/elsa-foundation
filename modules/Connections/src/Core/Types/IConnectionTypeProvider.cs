using Elsa.Connections.Core.Resolution;

namespace Elsa.Connections.Core.Types;

/// <summary>
/// A contributed kind of external-system connection. Enumerable: adding a provider never removes
/// another. Every implementation must declare supported schemes, non-secret settings, an allowed-hosts
/// policy, and a <see cref="TestAsync"/> implementation.
/// </summary>
public interface IConnectionTypeProvider
{
    ConnectionTypeDescriptor Descriptor { get; }

    /// <summary>
    /// Derives the host policy for a connection of this type from its stored settings.
    /// The default returns <see cref="Descriptor"/>.<see cref="ConnectionTypeDescriptor.Hosts"/>.
    /// </summary>
    AllowedHostsPolicy ResolveHosts(IReadOnlyDictionary<string, string> settings) => Descriptor.Hosts;

    /// <summary>
    /// The URLs in <paramref name="settings"/> that the connection sends its credential to. A type with such a setting must
    /// return it: moving it to another port or host then needs the permission to bind secrets.
    /// </summary>
    IReadOnlyList<Uri> EndpointsOf(IReadOnlyDictionary<string, string> settings) => [];

    Task<ConnectionTestResult> TestAsync(IResolvedConnection connection, CancellationToken cancellationToken = default);
}
