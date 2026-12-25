namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    private async Task<PreparedRoot?> PrepareRootCreatorParkAsync(WorkerRoot root, TurnCommit turn, PartitionFence fence,
        CancellationToken token)
    {
        var key = new InboxKey("root:" + root.Actor);
        if (turn.Row is not { Fault: { } fault } row || turn.Header is not { } header || turn.Journal is null ||
            turn.FoundationKept is not { Count: 1 } kept || !kept.TryGetValue(key, out var reason) || reason != ParkKeepReason.Consumed ||
            turn.Done is not [var consumed] || consumed != key || turn.Consumed.Count != 0 || turn.Sent.Count != 0 ||
            turn.Subscribed.Count != 0 || turn.Unsubscribed.Count != 0 || turn.Held is { Count: > 0 } ||
            turn != new TurnCommit(root.Actor, row, null, turn.Consumed, turn.Done, turn.Sent, turn.Subscribed, turn.Unsubscribed,
                turn.Journal, Unsubscribe: true, Held: turn.Held)
                { OpensPark = true, Header = header, FoundationKept = kept, FoundationRootChildSends = turn.FoundationRootChildSends })
            throw RootShape();

        if (await ReadPendingCreatorAsync(root, open: null, token) is not { } creator) return null;
        var start = creator.Start!;
        var initial = new InstanceRow(root.Actor, start.Model, start.Definition, InstanceStatus.Faulted, "null", 1, start.Parent,
            Fault: fault, History: start.History, Creation: 1, StartIntent: root.Fingerprint,
            ParentCreation: start.ParentCreation) { FoundationNullState = true };
        if (row != initial || header.TypeData != start.Definition || !StartLabels.Match(header.Labels, start.Labels) ||
            postgres && _ordinaryRoots is null && (!creator.BindFoundationChild || start.Parent is null))
            throw RootShape();
        RootChildEffects? effects = null;
        if (creator.BindFoundationChild && start.Parent is not null)
        {
            if (turn.FoundationRootChildSends is not [var notice] || notice != FoundationChildNotice.Create(row, null, final: false))
                throw RootShape();
            effects = PrepareRootChildEffects(root, row, turn.FoundationRootChildSends) ?? throw RootShape();
        }
        else if (turn.FoundationRootChildSends is not null) throw RootShape();
        var jobs = postgres ? new RootJobState(null, 0) : null;
        var prepared = PrepareFirstRoot(root.Tenant, root.Reference, creator, fence, null, row.StateVersion, header.TypeData,
            header.Labels, turn.Journal, jobState: jobs, status: row.Status, creatorFault: fault);
        return WithRootChildEffects(prepared, effects, row.Parent);
    }

    /// <summary>The first message of a workflow that has not taken its first turn, or null.</summary>
    /// <param name="open">Where to read it, or null to read it on its own.</param>
    private async Task<Message?> ReadPendingCreatorAsync(WorkerRoot root, KernelDb? open, CancellationToken token)
    {
        if (open is not null)
        {
            await using var engine = EngineDialect.For(open).Open(open);
            return await CreatorRows.ReadPendingAsync(engine, root.Tenant, root.Reference, token);
        }
        await using var snapshot = await StoreSnapshot.OpenAsync(create, token);
        return await CreatorRows.ReadPendingAsync(snapshot.Engine, root.Tenant, root.Reference, token);
    }
}
