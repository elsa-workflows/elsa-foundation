using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using static Elsa.Actors.Persistence.EntityFrameworkCore.Commits.EfStore;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// Saves the turn of a running workflow in the open transaction of <paramref name="db"/>: it settles the messages that the turn took,
/// and updates the workflow and its row in the list. The commit has already written the turn's journal, new messages and waits.
/// </summary>
internal sealed class RootTurnWriter(ActorDb db, DbContext engine, RootTurnCheckpoint turn)
{
    private readonly WorkerRoot _root = turn.Root;
    private readonly InstanceRow _after = turn.Row;
    private readonly bool _ends = turn.Row.Status != InstanceStatus.Running;

    /// <summary>False when the workflow or its messages are no longer what the turn ran on. The caller then rolls back.</summary>
    internal static async Task<bool> TrySaveAsync(ActorDb db, RootTurnCheckpoint turn, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await new RootTurnWriter(db, engine, turn).TrySaveAsync(token);
    }

    private async Task<bool> TrySaveAsync(CancellationToken token)
    {
        if (await HoldAsync(token) is not { } before) return false;
        RequireFit();
        var workflow = new HeldWorkflow(db, engine, before.Row);
        var inbox = new WorkflowInbox(db, engine, workflow.Row);
        if (!await TrySettleInputsAsync(inbox, token)) return false;
        if (turn.Recalls.Length > 0) await RecallAsync(inbox, turn.Recalls, token);
        // A cascade ends the assignments of its jobs page by page.
        if (_ends && before.Row.Jobs is not null && turn.ChildEffects?.JobPage is null)
            await OpenAssignments(engine, _root.Tenant, _root.Actor).ExecuteDeleteAsync(token);
        Update(workflow.Row);
        StageContributions(db, engine, turn.Contributions, _root.Tenant, _root.Reference, turn.JournalRevision);
        if (!await workflow.TrySaveAsync(token)) return false;

        if (before.HasTimers) await inbox.DeleteTimersAsync(token);
        return await ChildWriter.TrySaveAsync(db, engine, _root.Tenant, turn.ChildEffects, token);
    }

    private sealed record Before(StoredActor Row, bool HasTimers);

    /// <summary>
    /// Holds the workflow's row until the transaction ends, if the workflow still runs and nothing has changed it since the turn began. The host that
    /// owns the workflow is the only one that writes its timers, so these can be read without holding them. Only a turn that ends the workflow
    /// needs them.
    /// </summary>
    private Task<Before?> HoldAsync(CancellationToken token)
    {
        string[] settled = [.. turn.Inputs.Select(input => input.InboxKey.Id), .. turn.Recalls];
        var timers = engine.Set<StoredMessage>().Where(row => row.Partition == _root.Partition && row.Target == _root.Actor && row.EventMatch == null &&
            row.InboxScope == SelfRows.Scope && row.Kind == SelfRows.TimerWire && row.KeptBy == null && !settled.Contains(row.Id));
        return EngineDialect.For(db).Hold<StoredActor>(engine, "\"Id\" = {0}", _root.Actor)
            .Where(row => row.Partition == _root.Partition && row.Tenant == _root.Tenant && row.Reference == _root.Reference && !row.Retired &&
                row.ParkAt == null && row.Status == (int)InstanceStatus.Running && row.Revision == _after.Revision - 1)
            .Select(row => new Before(
                new StoredActor
                {
                    Id = row.Id, Partition = row.Partition, Tenant = row.Tenant, Reference = row.Reference, Revision = row.Revision, Status = row.Status,
                    Suspended = row.Suspended, Jobs = row.Jobs, NextJobGeneration = row.NextJobGeneration, Parent = row.Parent, Children = row.Children,
                    StateVersion = row.StateVersion, Header = row.Header
                },
                _ends && timers.Any()))
            .SingleOrDefaultAsync(token);
    }

    /// <summary>A running workflow also keeps room for the header that it ends with.</summary>
    private void RequireFit()
    {
        var reserve = _ends ? 0 : Math.Max(0, RootTerminalHeaderBytes(_after.Model, _after.Definition) - System.Text.Encoding.UTF8.GetByteCount(turn.Header));
        if (StableContentBytes(RootState.Prefix, turn.State, turn.Header, turn.Wire, _after.Jobs, reserve, _ends ? 0 : turn.Growth) > RootContentBytes)
            throw new StoreException(Failure.Definite, RootContentFailure);
    }

    /// <summary>A turn takes the result of a background job, or the first messages that are due.</summary>
    private async Task<bool> TrySettleInputsAsync(WorkflowInbox inbox, CancellationToken token) =>
        turn.EndsJob is { } grant ? await TryEndJobAsync(grant, token)
            : turn.Inputs is [{ FoundationJobResult: true } result]
            ? await Jobs.TryDeleteResultAsync(result, token)
            : await inbox.SettleDueAsync(_root.Reference, turn.Inputs.Select(input => input.InboxKey).ToArray(),
                turn.Inputs is [{ Operator: not null } command] ? [WithoutParkFacts(command)] : null, turn.Issuer, turn.CommandsOnly, token) is not null;

    private JobMessages Jobs => new(EngineDialect.For(db), engine, _root.Actor);

    /// <summary>Ends a job with a result that the owner has in memory. False when another attempt has the job.</summary>
    private async Task<bool> TryEndJobAsync(WorkerJobGrant grant, CancellationToken token)
    {
        // The lease and the deadline don't count: until another attempt has the job, only this owner can end it. A job that is released, as at its
        // deadline, keeps its attempt number until then.
        var job = new JobRegistration(grant.Job.Key, grant.Job.Generation);
        var key = DurableKeyJson.Write(job.Key);
        return await OpenAssignments(engine, _root.Tenant, _root.Actor).Where(row => row.Generation == job.Generation && row.JobKey == key &&
                row.AttemptNumber == grant.AttemptNumber && (row.Attempt == grant.Attempt || row.Attempt == null))
            .ExecuteDeleteAsync(token) == 1 && await Jobs.TryDeleteTicketAsync(job, token);
    }

    /// <summary>A recalled message can be gone already.</summary>
    private static Task RecallAsync(WorkflowInbox inbox, string[] ids, CancellationToken token) =>
        inbox.Messages.Where(row => row.InboxScope == SelfRows.Scope && ids.Contains(row.Id) && !row.Done).ExecuteDeleteAsync(token);

    private void Update(StoredActor row)
    {
        row.State = RootState.Prefix + turn.State;
        row.StateVersion = _after.StateVersion;
        row.Header = turn.Header;
        row.Status = (int)_after.Status;
        row.Revision = _after.Revision;
        row.WriteRevision = _after.Revision;
        row.Suspended = _after.Suspended;
        row.Jobs = _after.Jobs;
        row.NextJobGeneration = _after.NextJobGeneration;
        row.Children = _after.Children;
        if (_ends) (row.TerminalRevision, row.TerminalAt) = (_after.Revision, db.FencedAt);
        // The turn did not read the old state, so EF can't compare it.
        var wire = engine.Entry(row).Property(x => x.StateWire);
        wire.CurrentValue = CompressedContent.Compress(turn.Wire);
        wire.IsModified = true;
    }
}
