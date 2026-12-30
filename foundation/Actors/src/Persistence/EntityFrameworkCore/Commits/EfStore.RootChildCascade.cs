using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    internal const string RootChildCascadeWire = ChildWirePrefix + "cascade/1";
    internal sealed record RootCascadeJobs(JobRegistration[] Entries);
    internal sealed record RootCascadeJobPage(WorkerRoot Parent, JobRegistration[] Jobs);
    internal sealed record RootChildCascade(WorkerRoot Parent, long Revision, int Cursor, CreationAddress[] Children,
        RootCascadeJobs? Jobs = null);

    internal static RootChildEffects WithPendingChildCascade(WorkerRoot root, InstanceRow next, RootImage current,
        CascadeCommit cascade, RootChildEffects? effects, bool pagesJobs = false)
    {
        if (effects is null || !ChildRegistry.Read(current.Children).SequenceEqual(cascade.Entries.Children)) throw RootShape();
        return pagesJobs ? effects : WithChildCascadePages(root, next, cascade.Entries, effects);
    }

    // The first page of children is told with this commit. When there are more, a message to the workflow itself goes on with the next page.
    private static RootChildEffects WithChildCascadePages(WorkerRoot root, InstanceRow next, CascadeRegistry entries, RootChildEffects effects)
    {
        var dispatched = Math.Min(entries.Children.Length, CascadeProtocol.PageLimit - entries.Jobs.Length);
        return dispatched == entries.Children.Length ? effects : effects with { Cascade = new(root, next.Revision, dispatched, [.. entries.Children]) };
    }

    /// <summary>
    /// The cascade of a root's own Cancelled end (#6923). Its children are, in order, the stored registry without the
    /// children whose final notice this commit consumes, and its first page terminates exactly the head of that list.
    /// An operator's Terminate consumes no notice, so <see cref="WithPendingChildCascade"/> keeps the whole registry.
    /// </summary>
    internal static RootChildEffects? WithSettledChildCascade(WorkerRoot root, InstanceRow next, string? stored,
        IReadOnlyList<Message> consumed, CascadeCommit? cascade, RootChildEffects? effects, Func<string, string>? handle,
        bool pagesJobs = false)
    {
        var notices = consumed.Where(input => input.FoundationRootChildNotice && input.SenderCreation == 1);
        var residual = ChildRegistry.Residual(stored, notices, root.Actor, 1);
        var terminates = effects?.Inputs.Where(input => input.CascadeOrigin).ToArray() ?? [];
        if (cascade is not { Input: null, Entries.Children.IsEmpty: false })
            return residual.Count == 0 && terminates.Length == 0 && effects?.Cascade is null ? effects : throw RootShape();
        if (effects is null || handle is null || !residual.SequenceEqual(cascade.Entries.Children) ||
            residual.Any(child => child.Creation != 1)) throw RootShape();

        if (pagesJobs) return effects;
        var page = CascadeProtocol.Page(next, cascade.Entries, 0, next.Revision);
        var expected = page.Sent.Where(message => message.Kind == Kinds.Terminate).ToArray();
        var dispatched = Math.Min(residual.Count, CascadeProtocol.PageLimit - cascade.Entries.Jobs.Length);
        if (expected.Length != Math.Max(dispatched, 0) || terminates.Length != expected.Length) throw RootShape();
        for (var index = 0; index < expected.Length; index++)
            if (expected[index].Target.Id != residual[index].Id || terminates[index].Target.Id != residual[index].Id ||
                terminates[index].Id != handle("cascade:" + expected[index].Id)) throw RootShape();
        return dispatched == residual.Count
            ? effects : effects with { Cascade = new(root, next.Revision, dispatched, [.. residual]) };
    }

    /// <summary>The live child occurrences a turn consumes, decoded from their stored rows; null when one of them is gone.</summary>
    private async Task<Message[]?> ReadConsumedChildInputsAsync(WorkerRoot root, IReadOnlyList<InboxKey> consumed, ActorDb? pinnedScope,
        CancellationToken token)
    {
        var ids = consumed.Where(key => IsChildOccurrence(root, key)).Select(key => key.Id).Distinct().ToArray();
        await using var owned = pinnedScope is null ? create() : null;
        var db = pinnedScope ?? owned!;
        var rows = await db.Messages.AsNoTracking().Where(m => m.Target == root.Actor && m.Partition == root.Partition &&
            m.InboxScope == InboxKey.OccurrenceScope && m.EventMatch == null && ids.Contains(m.Id) && !m.Done)
            .OrderBy(m => m.Seq).ToListAsync(token);
        return rows.Count == ids.Length
            ? [.. rows.Select(record => DecodeRootInput(db, record, root.Reference, RootSelfIssuer))] : null;
    }

    // A worker-assignment store counts one logical job per entry, independent of how many physical rows represent it.
    private RootChildEffects WithPagedRootJobs(WorkerRoot root, InstanceRow next, CascadeRegistry registry, RootChildEffects? effects)
    {
        if (effects is null || _rootChildMessageHandle is not { } handle) throw RootShape();
        var page = CascadeProtocol.Page(next, registry, 0, next.Revision);
        var expected = page.Sent.Where(message => message.CascadeOrigin)
            .Select(message => (message.Target, message.TargetCreation, Id: handle("cascade:" + message.Id)));
        if (!expected.SequenceEqual(effects.Inputs.Where(message => message.CascadeOrigin)
            .Select(message => (message.Target, message.TargetCreation, message.Id))))
            throw RootShape();
        return effects with
        {
            JobPage = new(root, [.. page.Jobs]),
            Cascade = page.Next is not { } pending ? null :
                new(root, next.Revision, pending.Cursor, [.. registry.Children], new([.. registry.Jobs]))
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
