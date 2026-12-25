using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using static Kernel.EntityFramework.EfStore;
using StoredActor = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.InstanceEntity;
using StoredMessage = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.MessageEntity;
using StoredWait = Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities.SubscriptionEntity;

namespace Kernel.EntityFramework;

/// <summary>
/// Saves the turn of a running workflow in the open transaction of <paramref name="db"/>: it settles the messages that the turn took,
/// and updates the workflow and its row in the list. The commit has already written the turn's journal, new messages and waits.
/// </summary>
internal sealed class RootTurnWriter(KernelDb db, ActorFoundationDbContext engine, RootTurnCheckpoint turn)
{
    private readonly RootImage _before = turn.Current;
    private readonly string _actor = turn.Current.Actor.Id;
    private readonly int _partition = new InstanceRef(turn.Current.Actor.Id).Partition;
    private readonly bool _ends = turn.Status != InstanceStatus.Running;

    /// <summary>False when the workflow or its messages are no longer what the turn ran on. The caller then rolls back.</summary>
    internal static async Task<bool> TrySaveAsync(KernelDb db, RootTurnCheckpoint turn, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await new RootTurnWriter(db, engine, turn).TrySaveAsync(token);
    }

    private async Task<bool> TrySaveAsync(CancellationToken token)
    {
        if (await HoldAsync(token) is not { } before || !IsWhatTheTurnRanOn(before)) return false;
        RequireFit();
        var workflow = new HeldWorkflow(EngineDialect.For(db), engine, before.Row);
        var inbox = new WorkflowInbox(db, engine, workflow.Row);
        if (!(turn.TimedJob ? await SettleJobAsync(inbox, token) : await SettleDueInputsAsync(inbox, token))) return false;
        if (turn.Recalls is { Length: > 0 }) await RecallAsync(inbox, turn.Recalls, token);
        Update(workflow.Row);
        if (!await workflow.TrySaveAsync(token)) return false;

        if (before.HasTimers &&
            !await ClearTerminalRootSelfAsync(db, _before.Actor, _partition, _before.Revision, turn.Issue, includeImmediate: false, token))
            return false;
        return turn.ChildEffects is null || await turn.ChildEffects.BindAsync(db, turn.Tenant, token);
    }

    private sealed record Before(StoredActor Row, bool HasWaits, bool HasTimers);

    /// <summary>
    /// Holds the workflow's row until the transaction ends. The host that owns the workflow is the only one that writes its waits and
    /// timers, so these can be read without holding them. Only a turn that ends the workflow needs them.
    /// </summary>
    private Task<Before?> HoldAsync(CancellationToken token)
    {
        string[] settled = [.. turn.Inputs.Select(input => input.InboxKey.Id), .. turn.Recalls ?? []];
        var timers = engine.Set<StoredMessage>().Where(row => row.Partition == _partition && row.Target == _actor && row.EventMatch == null &&
            row.InboxScope == RootSelfScope && row.Kind == RootSelfTimerWire && row.KeptBy == null && !settled.Contains(row.Id));
        return EngineDialect.For(db).Hold<StoredActor>(engine, "\"Id\" = {0}", _actor)
            .Where(row => row.Partition == _partition && row.Tenant == turn.Tenant && row.Reference == turn.Reference && !row.Retired && row.ParkAt == null)
            .Select(row => new Before(
                new StoredActor
                {
                    Id = row.Id, Partition = row.Partition, Tenant = row.Tenant, Reference = row.Reference, Revision = row.Revision, Status = row.Status,
                    Suspended = row.Suspended, Jobs = row.Jobs, NextJobGeneration = row.NextJobGeneration, Parent = row.Parent, Children = row.Children,
                    ParkGeneration = row.ParkGeneration, StateVersion = row.StateVersion, Header = row.Header
                },
                _ends && engine.Set<StoredWait>().Any(wait => wait.Actor == _actor), _ends && timers.Any()))
            .SingleOrDefaultAsync(token);
    }

    private bool IsWhatTheTurnRanOn(Before before)
    {
        var row = before.Row;
        if (row.Revision != _before.Revision || row.Status != (int)InstanceStatus.Running || row.Suspended != _before.Suspended ||
            row.Jobs != _before.Jobs || row.NextJobGeneration != _before.NextJobGeneration || before.HasWaits) return false;
        var header = DurableKeyJson.Read<RootHeader>(row.Header!);
        return header.Model == _before.Model && header.Definition == _before.Definition;
    }

    /// <summary>A running workflow also keeps room for the header that it ends with.</summary>
    private void RequireFit()
    {
        var reserve = _ends ? 0 : Math.Max(0, RootTerminalHeaderBytes(_before.Model, _before.Definition) - System.Text.Encoding.UTF8.GetByteCount(turn.Header));
        if (StableContentBytes(RootState.Prefix, turn.State, turn.Header, turn.Wire, turn.Jobs, reserve, _ends ? 0 : turn.Growth) > RootContentBytes)
            throw new StoreException(Failure.Definite, RootContentFailure);
    }

    /// <summary>A turn for a background job takes its result, or its deadline together with its ticket.</summary>
    private async Task<bool> SettleJobAsync(WorkflowInbox inbox, CancellationToken token)
    {
        // The deadline can only end a job that has no result once it has passed.
        if (turn is { Inputs: [{ Due: { } deadline }, _], JobCompletion: null } && deadline > db.FencedAt) return false;
        var ids = turn.Inputs.Select(input => StoredJobId(input.InboxKey)).ToArray();
        var rows = await inbox.Messages.Where(row => row.InboxScope == RootTimedJobScope && ids.Contains(row.Id) && !row.Done)
            .OrderBy(row => row.Seq).ToListAsync(token);
        if (!rows.Select(row => DecodeRootTimedRow(WorkflowInbox.ToKernel(row))).SequenceEqual(turn.Inputs)) return false;
        await engine.Set<ProtectedTimedJobEntity>()
            .Where(row => row.Actor == _actor && row.InboxScope == RootTimedJobScope && ids.Contains(row.Id)).ExecuteDeleteAsync(token);
        rows.ForEach(row => WorkflowInbox.Settle(engine, row));
        return true;
    }

    /// <summary>Any other turn takes the first messages that are due.</summary>
    private async Task<bool> SettleDueInputsAsync(WorkflowInbox inbox, CancellationToken token) =>
        await inbox.SettleDueAsync(turn.Reference, turn.Inputs.Select(input => input.InboxKey).ToArray(), turn.Inputs, turn.Issue,
            commandsOnly: _before.Suspended || turn.WithheldInputs, token) is not null;

    /// <summary>A recalled message can be gone already.</summary>
    private static Task RecallAsync(WorkflowInbox inbox, string[] ids, CancellationToken token) =>
        inbox.Messages.Where(row => row.InboxScope == RootSelfScope && ids.Contains(row.Id) && !row.Done).ExecuteDeleteAsync(token);

    private void Update(StoredActor row)
    {
        row.State = RootState.Prefix + turn.State;
        row.StateVersion = turn.StateVersion;
        row.Header = turn.Header;
        row.Status = (int)turn.Status;
        row.Revision = turn.JournalRevision;
        row.WriteRevision = turn.JournalRevision;
        row.Suspended = turn.OperatorSuspension ?? row.Suspended;
        row.Jobs = turn.Jobs;
        row.NextJobGeneration = turn.JobState is null ? row.NextJobGeneration : turn.JobState.NextGeneration;
        if (turn.ChildEffects is { } children) row.Children = children.Children;
        if (_ends) (row.TerminalRevision, row.TerminalAt) = (turn.JournalRevision, db.FencedAt);
        // The turn did not read the old state, so EF can't compare it.
        var wire = engine.Entry(row).Property(x => x.StateWire);
        wire.CurrentValue = turn.Wire;
        wire.IsModified = true;
    }
}
