using Elsa.Actors.Addressing;
using Elsa.Actors.Storage;

namespace Elsa.Workflows.Engine.Durable;

/// <summary>
/// The start of a workflow that failed on its first turn, before it had any state. The workflow keeps it as a message to itself, because the
/// message that creates a workflow can't be delivered to one that exists. A recovery delivers it as the start again.
/// </summary>
internal static class FailedStart
{
    // The rest of the kind is the address of the workflow that started this one, if any.
    private const string KindPrefix = "elsa.failed-start/";

    /// <summary>No first turn sends this many messages, so the id is never that of another one.</summary>
    internal const int Ordinal = int.MaxValue;

    private static string Id(FoundationSelfIssuer issuer, string actor) =>
        FoundationSelfSend.Issue(issuer.Handle, CreationProtocol.Origin(actor, 1), 1, Ordinal, due: null);

    internal static InboxKey Key(FoundationSelfIssuer issuer, string actor) =>
        InboxKey.Issued(CreationProtocol.Origin(actor, 1) + "#" + Id(issuer, actor));

    internal static Message Create(FoundationSelfIssuer issuer, Message creator) =>
        FoundationSelfSend.Create(creator.Target.Id, 1, Id(issuer, creator.Target.Id), KindPrefix + creator.Sender, creator.Payload);

    internal static bool Is(FoundationSelfIssuer issuer, Message message) => message.InboxKey == Key(issuer, message.Target.Id);

    internal static bool Matches(FoundationSelfIssuer issuer, InstanceRow row, Message message) =>
        row.FoundationNullState && message.Target.Id == row.Id && Is(issuer, message);

    /// <summary>The workflow that started this one, or null when it was started from outside.</summary>
    internal static CreationAddress? Starter(Message message) => message.Kind.Length > KindPrefix.Length ? new(message.Kind[KindPrefix.Length..], 1) : null;
}
