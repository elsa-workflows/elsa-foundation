using Elsa.Connections.Core.Types;

namespace Elsa.Connections.Core.Credentials;

/// <summary>Everywhere a connection may send one of its credentials.</summary>
public sealed record CredentialDestinations(AllowedHostsPolicy Hosts, bool AllowInsecureHttp);
