using System.Text.Json.Nodes;

namespace Kernel.Native;

public sealed record OutboundHttpRequest(string Method, string Url, JsonNode? Body, IReadOnlyDictionary<string, string> Headers);
public sealed record HttpSendEffect(OutboundHttpRequest Request) : OutboundEffect
{
    public override string Key => Request.Headers["Idempotency-Key"];
}
