using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using static Elsa.Actors.Persistence.EntityFrameworkCore.Commits.EfStore;
using StoredActor = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.InstanceEntity;
using StoredMessage = Elsa.Actors.Persistence.Schema.EntityFrameworkCore.MessageEntity;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>
/// Saves turns of running workflows in the open transaction of <paramref name="db"/>: it settles the messages that the turns took,
/// and updates the workflows and their rows in the list. The commit has already written the turns' journals, new messages and waits.
/// </summary>
/// <remarks>
/// The commit of a busy owner holds the turns of many workflows. What every turn needs is therefore one round trip for all of them.
/// </remarks>
internal sealed class RootTurnWriter(ActorDb db, DbContext engine, IReadOnlyList<RootTurnCheckpoint> turns)
{
    private readonly EngineDialect _dialect = EngineDialect.For(db);

    /// <summary>False when a workflow or its messages are no longer what its turn ran on. The caller then rolls back.</summary>
    internal static async Task<bool> TrySaveAsync(ActorDb db, IReadOnlyList<RootTurnCheckpoint> turns, CancellationToken token)
    {
        await using var engine = EngineDialect.For(db).Open(db);
        return await new RootTurnWriter(db, engine, turns).TrySaveAsync(token);
    }

    private async Task<bool> TrySaveAsync(CancellationToken token)
    {
        if (await HoldAsync(token) is not { } before) return false;
        foreach (var turn in turns) RequireFit(turn);
        if (!await TryEndJobsAsync(token)) return false;
        var workflows = new List<HeldWorkflow>(turns.Count);
        foreach (var turn in turns)
        {
            var workflow = new HeldWorkflow(db, engine, before[turn.Root.Actor].Row);
            var inbox = new WorkflowInbox(db, engine, workflow.Row);
            if (!await TrySettleInputsAsync(turn, inbox, token)) return false;
            if (turn.Recalls.Length > 0) await RecallAsync(inbox, turn.Recalls, token);
            // A cascade ends the assignments of its jobs page by page.
            if (Ends(turn) && turn.ChildEffects?.JobPage is null && HasOtherJobs(turn, workflow.Row))
                await OpenAssignments(engine, turn.Root.Tenant, turn.Root.Actor).ExecuteDeleteAsync(token);
            Update(turn, workflow.Row);
            StageContributions(db, engine, turn.Contributions, turn.Root.Tenant, turn.Root.Reference, turn.JournalRevision);
            workflows.Add(workflow);
        }
        if (!await HeldWorkflow.TrySaveAsync(engine, workflows, token)) return false;

        foreach (var turn in turns)
        {
            if (before[turn.Root.Actor] is { HasTimers: true, Row: var row }) await new WorkflowInbox(db, engine, row).DeleteTimersAsync(token);
            if (!await ChildWriter.TrySaveAsync(db, engine, turn.Root.Tenant, turn.ChildEffects, token)) return false;
        }
        return true;
    }

    private static bool Ends(RootTurnCheckpoint turn) => turn.Row.Status != InstanceStatus.Running;

    private static bool HasOtherJobs(RootTurnCheckpoint turn, StoredActor before) =>
        JobRegistry.Read(before.Jobs).Any(job => job.Generation != turn.EndsJob?.Job.Generation);

    private sealed record Before(StoredActor Row, bool HasTimers);

    /// <summary>
    /// Holds the rows of the workflows until the transaction ends. Null unless every workflow still runs and nothing has changed it since its turn
    /// began. The host that owns a workflow is the only one that writes its timers, so these can be read without holding them. Only a turn that ends
    /// its workflow needs them.
    /// </summary>
    private async Task<Dictionary<string, Before>?> HoldAsync(CancellationToken token)
    {
        var ending = turns.Where(Ends).ToArray();
        var ended = Array.ConvertAll(ending, turn => turn.Root.Actor);
        string[] settled = [.. ending.SelectMany(turn => turn.Inputs.Select(input => input.InboxKey.Id).Concat(turn.Recalls))];
        var timers = engine.Set<StoredMessage>().Where(row => row.EventMatch == null && row.InboxScope == RootSelfScope && row.Kind == RootSelfTimerWire &&
            row.KeptBy == null && !settled.Contains(row.Id));
        var before = await _dialect.HoldWorkflows(engine, [.. turns.Select(turn => turn.Root.Actor)])
            .Where(row => !row.Retired && row.ParkAt == null && row.Status == (int)InstanceStatus.Running)
            .Select(row => new Before(
                new StoredActor
                {
                    Id = row.Id, Partition = row.Partition, Tenant = row.Tenant, Reference = row.Reference, Revision = row.Revision, Status = row.Status,
                    Suspended = row.Suspended, Jobs = row.Jobs, NextJobGeneration = row.NextJobGeneration, Parent = row.Parent, Children = row.Children,
                    StateVersion = row.StateVersion, Header = row.Header
                },
                ended.Contains(row.Id) && timers.Any(timer => timer.Partition == row.Partition && timer.Target == row.Id)))
            .ToDictionaryAsync(workflow => workflow.Row.Id, token);
        return turns.All(turn => before.TryGetValue(turn.Root.Actor, out var workflow) && workflow.Row is var row && row.Partition == turn.Root.Partition &&
            row.Tenant == turn.Root.Tenant && row.Reference == turn.Root.Reference && row.Revision == turn.Row.Revision - 1) ? before : null;
    }

    /// <summary>A running workflow also keeps room for the header that it ends with.</summary>
    private static void RequireFit(RootTurnCheckpoint turn)
    {
        var (row, ends) = (turn.Row, Ends(turn));
        var reserve = ends ? 0 : Math.Max(0, RootTerminalHeaderBytes(row.Model, row.Definition) - System.Text.Encoding.UTF8.GetByteCount(turn.Header));
        if (StableContentBytes(RootState.Prefix, turn.State, turn.Header, turn.Wire, row.Jobs, reserve, ends ? 0 : turn.Growth) > RootContentBytes)
            throw new StoreException(Failure.Definite, RootContentFailure);
    }

    /// <summary>Ends the jobs whose results the owner had in memory. False when another attempt has one of them.</summary>
    private async Task<bool> TryEndJobsAsync(CancellationToken token)
    {
        // The lease and the deadline don't count: until another attempt has the job, only this owner can end it. A job that is released, as at its
        // deadline, keeps its attempt number until then.
        object?[][] jobs = [.. turns.Where(turn => turn.EndsJob is not null).Select(turn => (object?[])[turn.Root.Tenant, turn.Root.Partition,
            turn.Root.Actor, turn.EndsJob!.Job.Generation, DurableKeyJson.Write(turn.EndsJob.Job.Key), turn.EndsJob.AttemptNumber, turn.EndsJob.Attempt])];
        if (jobs.Length == 0) return true;
        var dialect = _dialect.Commit;
        var command = new OwnedCommand(dialect, db.Model);
        var assignment = engine.Model.FindEntityType(typeof(WorkerAssignmentEntity))!;
        SetColumn Column(string name, bool seeks = false) => new(name, assignment.FindProperty(name)!, seeks);
        SetColumn[] columns =
        [
            Column(nameof(WorkerAssignmentEntity.Tenant), seeks: true), Column(nameof(WorkerAssignmentEntity.Partition), seeks: true),
            Column(nameof(WorkerAssignmentEntity.Actor), seeks: true), Column(nameof(WorkerAssignmentEntity.Generation), seeks: true),
            Column(nameof(WorkerAssignmentEntity.JobKey)), Column(nameof(WorkerAssignmentEntity.AttemptNumber)), Column(nameof(WorkerAssignmentEntity.Attempt))
        ];
        dialect.Checked(command, dialect.DeleteJoin("elsa_engine_worker_assignment", dialect.Set(command, "s", columns, jobs), """
            t."Tenant" = s."vTenant" AND t."Partition" = s."vPartition" AND t."Actor" = s."vActor" AND t."Creation" = 1 AND
            t."Generation" = s."vGeneration" AND t."JobKey" = s."vJobKey" AND t."ReceiptUntil" IS NULL AND
            t."AttemptNumber" = s."vAttemptNumber" AND (t."Attempt" = s."vAttempt" OR t."Attempt" IS NULL)
            """), jobs.Length);
        // A job has a ticket and a deadline until it ends.
        dialect.Checked(command, dialect.DeleteJoin("elsa_engine_message", dialect.Set(command, "s", columns[1..4], Array.ConvertAll(jobs, job => job[1..4])), $"""
            t."Partition" = s."vPartition" AND t."Target" = s."vActor" AND t."JobGeneration" = s."vGeneration" AND
            t."InboxScope" = {RootTimedJobScope} AND t."EventMatch" IS NULL AND t."Done" = {dialect.False} AND t."Kind" <> '{Kinds.JobFinished}'
            """), 2 * jobs.Length);
        return (await RunAsync(db, dialect, command, fenceIgnoresCount: false, token)).Landed;
    }

    /// <summary>A turn takes the result of a background job, or the first messages that are due.</summary>
    private async Task<bool> TrySettleInputsAsync(RootTurnCheckpoint turn, WorkflowInbox inbox, CancellationToken token) =>
        turn.EndsJob is not null || (turn.Inputs is [{ FoundationJobResult: true } result]
            ? await new JobMessages(_dialect, engine, turn.Root.Actor).TryDeleteResultAsync(result, token)
            : await inbox.SettleDueAsync(turn.Root.Reference, turn.Inputs.Select(input => input.InboxKey).ToArray(),
                turn.Inputs is [{ Operator: not null } command] ? [WithoutParkFacts(command)] : null, turn.Issuer, turn.CommandsOnly, token) is not null);

    /// <summary>A recalled message can be gone already.</summary>
    private static Task RecallAsync(WorkflowInbox inbox, string[] ids, CancellationToken token) =>
        inbox.Messages.Where(row => row.InboxScope == RootSelfScope && ids.Contains(row.Id) && !row.Done).ExecuteDeleteAsync(token);

    private void Update(RootTurnCheckpoint turn, StoredActor row)
    {
        var after = turn.Row;
        row.State = RootState.Prefix + turn.State;
        row.StateVersion = after.StateVersion;
        row.Header = turn.Header;
        row.Status = (int)after.Status;
        row.Revision = after.Revision;
        row.WriteRevision = after.Revision;
        row.Suspended = after.Suspended;
        row.Jobs = after.Jobs;
        row.NextJobGeneration = after.NextJobGeneration;
        row.Children = after.Children;
        if (Ends(turn)) (row.TerminalRevision, row.TerminalAt) = (after.Revision, db.FencedAt);
        // The turn did not read the old state, so EF can't compare it.
        var wire = engine.Entry(row).Property(x => x.StateWire);
        wire.CurrentValue = CompressedContent.Compress(turn.Wire);
        wire.IsModified = true;
    }
}
