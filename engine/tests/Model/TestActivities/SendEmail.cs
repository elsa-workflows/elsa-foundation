namespace Elsa.Workflows.Engine.Model;

/// <summary>
/// An outbound email (round 5 C). Not replay-safe, so External; the host sends it. The effect key is the local part of the
/// message's <c>Message-ID</c>, so a mail server or client that deduplicates by it keeps one copy of a repeat. The
/// domain is the prototype's constant; in a product it is the sending host's.
/// </summary>
[External]
internal sealed class SendEmail : Activity
{
    public const string MessageIdDomain = "workflows.elsa.invalid";

    [Input] public string To { get; set; } = "";
    [Input] public string Subject { get; set; } = "";
    [Input] public string Body { get; set; } = "";

    public static string MessageId(string effectKey) => $"<{effectKey}@{MessageIdDomain}>";

    protected override ValueTask<Transition> ExecuteAsync(TestContext context) =>
        new(Complete().With(PrototypeEffects.Send(context, new EmailSendEffect(
            new OutboundEmail(To, Subject, Body, MessageId(context.EffectKey))))));
}

internal static partial class TestWf
{
    public static Node Email(string id, Binding to, Binding subject, Binding body) => Node<SendEmail>(id, ("To", to), ("Subject", subject), ("Body", body));
}
