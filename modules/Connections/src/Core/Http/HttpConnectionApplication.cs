using Elsa.Connections.Core.Types;

namespace Elsa.Connections.Core.Http;

internal sealed class HttpConnectionApplication
{
    public required string ConnectionName { get; init; }
    public required AllowedHostsPolicy Hosts { get; init; }
    public required bool AllowInsecureHttp { get; init; }
    public HashSet<string> HeaderNames { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> QueryNames { get; } = new(StringComparer.OrdinalIgnoreCase);
}
