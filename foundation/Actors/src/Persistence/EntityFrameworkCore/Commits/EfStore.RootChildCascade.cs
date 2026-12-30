using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    internal const string RootChildCascadeWire = ChildWirePrefix + "cascade/1";
    internal sealed record RootCascadeJobs(JobRegistration[] Entries);
    internal sealed record RootCascadeJobPage(WorkerRoot Parent, JobRegistration[] Jobs);
    internal sealed record RootChildCascade(WorkerRoot Parent, long Revision, int Cursor, CreationAddress[] Children,
        RootCascadeJobs? Jobs = null);

    /// <summary>
    /// What the end of a workflow tells its children and does to its jobs with this commit. When there is more than a page of them, a message to the
    /// workflow itself goes on with the next page.
    /// </summary>
    private static RootChildEffects WithCascade(WorkerRoot root, InstanceRow next, CascadeRegistry registry, RootChildEffects? effects)
    {
        if (effects is null) throw RootShape();
        var page = CascadeProtocol.Page(next, registry, 0, next.Revision);
        return effects with
        {
            JobPage = page.Jobs.Count == 0 ? null : new(root, [.. page.Jobs]),
            Cascade = page.Next is not { } pending ? null :
                new(root, next.Revision, pending.Cursor, [.. registry.Children], registry.Jobs.IsEmpty ? null : new([.. registry.Jobs]))
        };
    }

    internal static string ChildCascadePrefix(string reference) => reference + "/child/cascade/";

    internal static string ChildCascadeKey(string reference, long revision, int cursor) =>
        ChildCascadePrefix(reference) + FormattableString.Invariant($"{revision}.{cursor}");

    private static Message DecodeChildCascadeControl(MessageEntity row, string reference)
    {
        if (row.Kind != Kinds.Cascade || row.Sender != row.Target || row.InboxScope != InboxKey.OccurrenceScope ||
            !row.Id.StartsWith(ChildCascadePrefix(reference), StringComparison.Ordinal) || row.Due != 0 ||
            row.Payload is not null || row.KeepUntil is not null || row.ReplyTo is not null || row.JobGeneration != 0)
            throw new StoreException(Failure.Definite, "Invalid child cascade control.");
        return new Message(row.Id, new(row.Target), Kinds.Cascade, Sender: row.Sender, TargetCreation: 1, SenderCreation: 1)
            .WithInboxScope(InboxKey.OccurrenceScope);
    }
}
