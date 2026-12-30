using Elsa.Connections.Core.Types;

namespace Elsa.Connections.Core.Credentials;

/// <summary>Everywhere a connection may send one of its credentials.</summary>
/// <param name="Endpoints">The URLs that the settings name exactly. Unlike a host, each one fixes the scheme and the port.</param>
public sealed record CredentialDestinations(AllowedHostsPolicy Hosts, bool AllowInsecureHttp, IReadOnlyList<Uri> Endpoints);
