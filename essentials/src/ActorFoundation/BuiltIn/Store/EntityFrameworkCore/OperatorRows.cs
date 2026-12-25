using Kernel.Durable;
using Kernel.Foundation.Hosting;

namespace Kernel.EntityFramework;

/// <summary>The checkpoint columns that decide whether an operator command fits.</summary>
internal sealed record OperatorTargetRow(InstanceStatus Status, bool Suspended, long? TerminalRevision, long? TerminalAt, long? ParkRevision,
    long? ParkAt, bool Clearing, string? Header)
{
    // A mark that is only half there still counts. No selection can match it, because a selection has both parts.
    internal OperatorTarget Read() => new(Status, Suspended,
        TerminalRevision is null && TerminalAt is null ? null : new(TerminalRevision ?? 0, TerminalAt ?? 0),
        ParkRevision is null && ParkAt is null ? null : new(ParkRevision ?? 0, ParkAt ?? 0), Clearing, Header);
}

/// <summary>Reads the inbox rows of operator commands back. Every engine keeps them in the same columns.</summary>
internal static class OperatorRows
{
    internal static Message Decode(MessageEntity row, string reference)
    {
        if (!OperatorEnvelope.IsOccurrence(new(row.Id, row.InboxScope)) || row.EventMatch is not null || row.Payload is not null ||
            row.Sender is not null || row.JobGeneration != 0 || row.KeepUntil is not { } until)
            throw new StoreException(Failure.Definite, "Unexpected stored one-way operator envelope.");
        var command = OperatorEnvelope.Read(row.Start, reference, row.Id, row.Kind, row.Due, row.ReplyTo is not null);
        if (row.ReplyTo is { } route && !OperatorEnvelope.IsReply(route))
            throw new StoreException(Failure.Definite, "Unexpected stored operator reply route.");
        var header = command.Header;
        var suffix = row.Id.LastIndexOf('/');
        return FoundationIngressAddress.Occurrence(header.Operation, row.Id[..suffix], row.Id[(suffix + 1)..], new(row.Target),
            header.Creation, row.Kind, null, Due(header, row.Due), until, row.ReplyTo, new(null)
            {
                QualifiedTerminal = header.Terminal, DeleteTarget = command.ThenDelete ? reference : null,
                RootThenDelete = command.ThenDelete, RetentionDelete = command.ByRetention, RootHeldReply = command.Held,
                RecoverMode = row.Kind == Kinds.Recover
                    ? header.FailedDeliveryProof is not null ? ParkRecoveryMode.Retry : ParkRecoveryMode.Resume
                    : null,
                FailedDeliveryProof = header.FailedDeliveryProof, RootParkMark = header.Park, RootParkWindow = header.Window,
                RootParkClear = header.Clear == true
            });
    }

    /// <summary>What an inspection of the inbox shows of a command.</summary>
    internal static (string Id, string Kind, long? Due) Inspect(string? text, string reference, string occurrence, string kind, long due,
        bool hasReply)
    {
        var header = OperatorEnvelope.Read(text, reference, occurrence, kind, due, hasReply).Header;
        return (header.Operation, kind, Due(header, due));
    }

    private static long? Due(OperatorEnvelope.Stored header, long due) => due != 0 || header.ExplicitZeroDue ? due : null;
}
