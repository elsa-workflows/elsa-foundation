using System.Text.Json.Nodes;

namespace Elsa.Workflows.Engine.Model;

/// <summary>
/// An effect on the outside world that is not replay-safe, performed by the host (round 5 C). <see cref="Key"/> is the
/// effect key the activity put where the receiver looks for a repeat: an HTTP request's <c>Idempotency-Key</c> header,
/// an email's <c>Message-ID</c>. The activity derives it from <see cref="ActivityContext.EffectKey"/>; the host sends it
/// as it is. It runs at least once: whether a repeat is dropped is the receiver's business.
/// </summary>
internal abstract record OutboundEffect
{
    public abstract string Key { get; }
}

internal sealed record OutboundEmail(string To, string Subject, string Body, string MessageId);
internal sealed record EmailSendEffect(OutboundEmail Mail) : OutboundEffect
{
    public override string Key => Mail.MessageId;
}

internal sealed record OutboundHttpRequest(string Method, string Url, JsonNode? Body, IReadOnlyDictionary<string, string> Headers);
internal sealed record HttpSendEffect(OutboundHttpRequest Request) : OutboundEffect
{
    public override string Key => Request.Headers["Idempotency-Key"];
}
