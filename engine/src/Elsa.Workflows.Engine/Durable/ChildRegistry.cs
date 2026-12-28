using System.Text.Json;
using Elsa.Actors.Addressing;

namespace Elsa.Workflows.Engine.Durable;

internal static class ChildRegistry
{
    internal static List<CreationAddress> Read(string? json)
    {
        if (json is null) return [];
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateArray().Select(item => item.ValueKind == JsonValueKind.String
            ? new CreationAddress(item.GetString()!, 0) : item.Deserialize<CreationAddress>()!).ToList();
    }

    /// <summary>
    /// The children a cancelling turn's cascade must name, in order: the stored registry without the senders of the final
    /// ChildFinished notices the turn consumes that address this exact parent life (#6923). The caller passes validated
    /// envelopes only. A non-final notice, or one for another target or creation, closes no entry.
    /// </summary>
    internal static List<CreationAddress> Residual(string? stored, IEnumerable<Message> consumed, string parent, long creation)
    {
        var children = Read(stored);
        foreach (var notice in consumed)
            if (notice is { Kind: Kinds.ChildFinished, Sender: { } sender, Payload: not null } && notice.Target.Id == parent &&
                (notice.TargetCreation ?? 0) == creation &&
                notice.Read<FoundationChildNotice>() is { Final: true } body && body.Child == sender && body.Creation == notice.SenderCreation)
                children.Remove(new(sender, notice.SenderCreation));
        return children;
    }

    internal static string? Write(List<CreationAddress> children) => children.Count == 0 ? null
        : children.All(c => c.Creation == 0) ? Json.Write(children.Select(c => c.Id).ToList()) : Json.Write(children);
}
