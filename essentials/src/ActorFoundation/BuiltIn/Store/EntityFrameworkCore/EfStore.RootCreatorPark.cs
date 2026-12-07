namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private static string KeptRootCreator(KernelDb db, string row) => $"""
        ({row}."InboxScope" = 0 AND {row}."Kind" = '{Kinds.Start}' AND {row}."Id" = 'root:' || {row}."Target"
            {(db.UsesRootAuthoredEvents ? "" : $"AND {row}.\"Sender\" IS NOT NULL")}
            AND {row}."FoundationKeptBy" = {(short)ParkKeepReason.Consumed})
        """;

    private async Task<PreparedRoot?> PrepareRootCreatorParkAsync(WorkerRoot root, TurnCommit turn, PartitionFence fence,
        CancellationToken token)
    {
        var key = new InboxKey("root:" + root.Actor);
        if (turn.Row is not { Fault: { } fault } row || turn.FoundationHeader is not { } header || turn.Journal is null ||
            turn.FoundationKept is not { Count: 1 } kept || !kept.TryGetValue(key, out var reason) || reason != ParkKeepReason.Consumed ||
            turn.Done is not [var consumed] || consumed != key || turn.Consumed.Count != 0 || turn.Sent.Count != 0 ||
            turn.Subscribed.Count != 0 || turn.Unsubscribed.Count != 0 || turn.Held is { Count: > 0 } ||
            turn != new TurnCommit(root.Actor, row, null, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed, turn.Unsubscribed,
                turn.Journal, Unsubscribe: true, Held: turn.Held)
                { OpensPark = true, FoundationHeader = header, FoundationKept = kept, FoundationRootChildSends = turn.FoundationRootChildSends })
            throw RootShape();

        Message? creator;
        await using (var db = create())
            creator = await ParkCheckpointStatements.For(db).ReadPendingCreatorAsync(db, root.Tenant, root.Reference, token);
        if (creator is null) return null;
        var start = creator.Start!;
        var initial = new InstanceRow(root.Actor, start.Model, start.Definition, InstanceStatus.Faulted, "null", 1, start.Parent,
            Fault: fault, History: start.History, Creation: 1, StartIntent: root.Fingerprint,
            ParentCreation: start.ParentCreation) { FoundationNullState = true };
        if (row != initial || header.TypeData != start.Definition || !StartLabels.Match(header.Labels, start.Labels) ||
            postgres && _ordinaryRoots?.PublishesAuthoredEvents != true && (!creator.BindFoundationChild || start.Parent is null))
            throw RootShape();
        RootChildEffects? effects = null;
        if (creator.BindFoundationChild && start.Parent is not null)
        {
            if (turn.FoundationRootChildSends is not [var notice] || notice != FoundationChildNotice.Create(row, null, final: false))
                throw RootShape();
            effects = PrepareRootChildEffects(root, row, turn.FoundationRootChildSends) ?? throw RootShape();
        }
        else if (turn.FoundationRootChildSends is not null) throw RootShape();
        var jobs = postgres && RootJobsEnabled ? new RootJobState(null, 0) : null;
        var prepared = PrepareFirstRoot(root.Tenant, root.Reference, creator, fence, null, row.StateVersion, header.TypeData,
            header.Labels, turn.Journal, jobState: jobs, status: row.Status, creatorFault: fault);
        return WithRootChildEffects(prepared, effects, row.Parent);
    }
}
