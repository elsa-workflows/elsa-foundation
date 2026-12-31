namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>Reads a row of a workflow's inbox back as the message that its owner handles.</summary>
internal static class InboxRows
{
    /// <summary>The message in <paramref name="row"/>, which is not the workflow's first one.</summary>
    /// <param name="reference">The reference of the workflow that the row is for.</param>
    /// <param name="issuer">Proves the workflow's messages to itself. Without it such a row is refused.</param>
    /// <param name="timed">Whether the caller takes a job's ticket, deadline or result. Otherwise such a row is refused.</param>
    internal static Message Decode(ActorDb db, MessageEntity row, string reference, FoundationSelfIssuer? issuer, bool timed = false) =>
        row.InboxScope switch
        {
            JobRows.Scope => timed ? JobRows.Decode(row) : throw new RootShapeRefusal(),
            SelfRows.Scope => SelfRows.Decode(row, issuer),
            InboxKey.OccurrenceScope when ChildRows.TryDecode(row, reference) is { } message => message,
            _ => OperatorEnvelope.IsOccurrence(new(row.Id, row.InboxScope))
                ? OperatorRows.Decode(row, reference)
                : DirectRows.Decode(db, row, reference)
        };
}
