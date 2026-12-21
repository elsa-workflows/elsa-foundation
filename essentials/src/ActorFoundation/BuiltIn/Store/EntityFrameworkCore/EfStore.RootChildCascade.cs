using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal const string RootChildCascadeWire = "!kernel-child-cascade/1";
    internal static readonly string RootChildCascadeRow =
        FormattableString.Invariant($"""(m."InboxScope" = {InboxKey.FoundationOccurrenceScope} AND m."Start" = '{RootChildCascadeWire}')""");
    internal static readonly string RootChildCascadePollFilter = $"""
        AND ({RootChildCascadeRow} OR NOT EXISTS (
            SELECT 1 FROM "FoundationRootChildCascades" children WHERE children."Reference" = b."Reference"))
        """;
    private static readonly string RootChildPriorityPoll = $"""
        {RootChildCascadeRow} OR EXISTS (SELECT 1 FROM "Instances" child
            WHERE child."Id" = m."Target" AND child."Partition" = m."Partition" AND child."Suspended"
            AND {RootChildTerminatePredicate("m", "child")}) OR
        """;
    internal sealed record RootChildCascade(WorkerRoot Parent, long Revision, int Cursor, CreationAddress[] Children);

    internal static RootChildEffects WithPendingChildCascade(WorkerRoot root, InstanceRow next, RootImage current,
        CascadeCommit cascade, RootChildEffects? effects)
    {
        if (effects is null || !ChildRegistry.Read(current.Children).SequenceEqual(cascade.Entries.Children)) throw RootShape();
        var dispatched = Math.Min(cascade.Entries.Children.Length, CascadeProtocol.PageLimit - cascade.Entries.Jobs.Length);
        return dispatched == cascade.Entries.Children.Length
            ? effects : effects with { Cascade = new(root, next.Revision, dispatched, cascade.Entries.Children.ToArray()) };
    }

    /// <summary>
    /// The cascade of a root's own Cancelled end (#6923). Its children are, in order, the stored registry without the
    /// children whose final notice this commit consumes, and its first page terminates exactly the head of that list.
    /// An operator's Terminate consumes no notice, so <see cref="WithPendingChildCascade"/> keeps the whole registry.
    /// </summary>
    internal static RootChildEffects? WithSettledChildCascade(WorkerRoot root, InstanceRow next, string? stored,
        IReadOnlyList<Message> consumed, CascadeCommit? cascade, RootChildEffects? effects, Func<string, string>? handle)
    {
        var notices = consumed.Where(input => input.FoundationRootChildNotice && input.SenderCreation == 1);
        var residual = ChildRegistry.Residual(stored, notices, root.Actor, 1);
        var terminates = effects?.Inputs.Where(input => input.CascadeOrigin).ToArray() ?? [];
        if (cascade is not { Input: null, Entries.Children.IsEmpty: false })
            return residual.Count == 0 && terminates.Length == 0 && effects?.Cascade is null ? effects : throw RootShape();
        if (effects is null || handle is null || !residual.SequenceEqual(cascade.Entries.Children) ||
            residual.Any(child => child.Creation != 1)) throw RootShape();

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
    private async Task<Message[]?> ReadConsumedChildInputsAsync(WorkerRoot root, IReadOnlyList<InboxKey> consumed, KernelDb? pinnedScope,
        CancellationToken token)
    {
        var ids = consumed.Where(key => IsChildOccurrence(root, key)).Select(key => key.Id).Distinct().ToArray();
        await using var owned = pinnedScope is null ? create() : null;
        var db = pinnedScope ?? owned!;
        var messages = RootSelfIssuer is not null ? RootWorkerStatements.For(db).TurnInputs(db) : db.Messages;
        var rows = await messages.AsNoTracking().Where(m => m.Target == root.Actor && m.Partition == root.Partition &&
            m.InboxScope == InboxKey.FoundationOccurrenceScope && m.EventMatch == null && ids.Contains(m.Id) && !m.Done)
            .OrderBy(m => m.Seq).ToListAsync(token);
        return rows.Count == ids.Length
            ? [.. rows.Select(record => DecodeRootInput(db, record, root.Reference, RootSelfIssuer, RootJobsEnabled))] : null;
    }

    internal static Task InstallRootChildCascadeAsync(KernelDb db, CancellationToken token) =>
        db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE IF NOT EXISTS "FoundationRootChildCascades" (
                "Reference" text COLLATE "C" PRIMARY KEY REFERENCES "FoundationRootBirths" ("Reference"),
                "Revision" bigint NOT NULL CHECK ("Revision" > 0),
                "Cursor" integer NOT NULL CHECK ("Cursor" > 0),
                "Children" jsonb NOT NULL CHECK ("Cursor" < jsonb_array_length("Children")));
            """, token);

    internal static string ChildCascadePrefix(string reference) => reference + "/child/cascade/";

    private static string ChildCascadeKey(string reference, long revision, int cursor) =>
        ChildCascadePrefix(reference) + FormattableString.Invariant($"{revision}.{cursor}");

    private static Message DecodeChildCascadeControl(MessageEntity row, string reference)
    {
        if (row.Kind != Kinds.Cascade || row.Sender != row.Target || row.InboxScope != InboxKey.FoundationOccurrenceScope ||
            !row.Id.StartsWith(ChildCascadePrefix(reference), StringComparison.Ordinal) || row.Due != 0 ||
            row.Payload is not null || row.KeepUntil is not null || row.ReplyTo is not null || row.JobGeneration != 0)
            throw new StoreException(Failure.Definite, "Invalid PostgreSQL child cascade control.");
        return new Message(row.Id, new(row.Target), Kinds.Cascade, Sender: row.Sender, TargetCreation: 1, SenderCreation: 1)
            .WithInboxScope(InboxKey.FoundationOccurrenceScope);
    }

    private static async Task<bool> OpenRootChildCascadeAsync(KernelDb db, RootChildCascade cascade, CancellationToken token)
    {
        return await RootChildStatements.For(db).OpenCascadeAsync(db, cascade.Parent.Reference, cascade.Revision, cascade.Cursor,
                Json.Write(cascade.Children), token) == 1 &&
            await EnqueueRootChildCascadeAsync(db, cascade.Parent, cascade.Revision, cascade.Cursor, token);
    }

    private static async Task<bool> EnqueueRootChildCascadeAsync(KernelDb db, WorkerRoot parent, long revision, int cursor,
        CancellationToken token)
    {
        return await RootChildStatements.For(db).EnqueueCascadeAsync(db, parent, ChildCascadeKey(parent.Reference, revision, cursor),
            token) == 1;
    }

    internal static async Task<bool> DrainRootChildCascadeAsync(KernelDb db, WorkerRoot parent, IReadOnlyList<InboxKey> keys,
        Func<string, CreationAddress, string>? reference, Func<string, string>? handle, CancellationToken token)
    {
        var controls = keys.Where(key => key.Scope == InboxKey.FoundationOccurrenceScope &&
            key.Id.StartsWith(ChildCascadePrefix(parent.Reference), StringComparison.Ordinal)).ToArray();
        if (controls.Length == 0) return true;
        if (controls is not [var control] || reference is null || handle is null) return false;
        var statements = RootChildStatements.For(db);
        var pending = await statements.ReadCascadeAsync(db, parent.Reference, token);
        if (pending is null || control.Id != ChildCascadeKey(parent.Reference, pending.Revision, pending.Cursor)) return false;
        var children = Json.Read<CreationAddress[]>(pending.Children);
        var count = Math.Min(CascadeProtocol.PageLimit, children.Length - pending.Cursor);
        if (count <= 0) return false;
        var page = new Message[count];
        var origin = CreationProtocol.Origin(parent.Actor, 1);
        for (var index = 0; index < count; index++)
        {
            var child = children[pending.Cursor + index];
            if (child.Creation != 1) return false;
            var id = handle(FormattableString.Invariant($"cascade:{origin}#cascade-child:{pending.Revision}:{pending.Cursor + index}"));
            page[index] = new Message(id, new(child.Id), Kinds.Terminate, Sender: parent.Actor, TargetCreation: 1, SenderCreation: 1)
                { StorageId = ChildOccurrence(reference(parent.Tenant, child), id) };
        }
        await BindRootChildInputsAsync(db, parent.Tenant, page, token);

        var cursor = pending.Cursor + count;
        if (cursor == children.Length)
            return await statements.DeleteCascadeAsync(db, parent.Reference, pending.Revision, pending.Cursor, token) == 1;
        return await statements.AdvanceCascadeAsync(db, parent.Reference, pending.Revision, pending.Cursor, cursor, token) == 1 &&
            await EnqueueRootChildCascadeAsync(db, parent, pending.Revision, cursor, token);
    }
}
