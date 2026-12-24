using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal const string TimedJobPublicationClockQuery = "root-timed-job-publication-clock";

    internal async ValueTask<long> ReadRootTimedJobPublicationTimeAsync(CancellationToken token)
    {
        await using var db = create();
        if (!RootTimedJobSettlementEnabled || !db.UsesRootTimedJobSettlement) throw RootShape();
        await RequireSqliteOperationalFormatAsync(db, token);
        return await RootSelfStatements.For(db).ReadTimedJobClockAsync(db, token);
    }

    private static string? DeadlineActor(InboxKey key)
    {
        if (key.Scope != -1 || key.Match is not null || !key.Id.StartsWith('c')) return null;
        var split = key.Id.IndexOf('_');
        if (split < 2 || !int.TryParse(key.Id.AsSpan(1, split - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
            length <= 0 || length > key.Id.Length - split - 1) return null;
        var actor = key.Id.Substring(split + 1, length);
        var prefix = CreationProtocol.Origin(actor, 1) + "#job-deadline:";
        return key.Id.StartsWith(prefix, StringComparison.Ordinal) &&
            long.TryParse(key.Id.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var generation) &&
            key.Id == DurableTurn.FoundationJobDeadlineId(actor, 1, generation) ? actor : null;
    }

    private static Message DecodeRootTimedRow(MessageEntity row)
    {
        if (row.Kind == Kinds.Job) return DecodeRootJob(row, timed: true);
        if (row.Payload is null || row.EventMatch is not null || row.Start is not null || row.Sender != row.Target ||
            row.KeepUntil is not null || row.ReplyTo is not null || row.JobGeneration is < 0 or long.MaxValue) throw RootShape();
        var message = row.Kind switch
        {
            Kinds.JobDeadline when row.Due > 0 && Json.Read<JobDeadline>(row.Payload) is { Key.Length: > 0 } timer =>
                RootJobTicket.Deadline(row.Target, timer.Key, row.JobGeneration, row.Due),
            Kinds.JobFinished when row.Due == 0 && Json.Read<JobFinished>(row.Payload) is { Key.Length: > 0 } outcome =>
                RootJobTicket.RecordedResult(row.Target, outcome.Key, row.JobGeneration, row.Payload),
            _ => throw RootShape()
        };
        return row.Id == StoredJobId(message.InboxKey) && row.Payload == message.Payload ? message : throw RootShape();
    }

    private void RequireRootTimedIssuance(TurnCommit turn, InstanceRow row)
    {
        // Running roots issue authenticated ticket and deadline pairs. A Faulted root issues neither.
        var sent = RootSelfIssuer is null ? turn.Sent : turn.Sent.Where(RootJobTicket.IsTimedSend).ToArray();
        if (sent.Count != 0 && (row.Status == InstanceStatus.Faulted || !RootJobTicket.StartsTimedJobs(sent, row.Id, row.Model, RootMultiTimedJobsEnabled)))
            throw RootShape();
    }

    private async Task<PreparedRoot?> PrepareRootTimedTurnAsync(WorkerRoot root, TurnCommit turn, InstanceRow row, string? state,
        RootImage current, PartitionFence fence, Message[] wires, KernelDb? pinnedScope, CancellationToken token)
    {
        if (turn.Done.Count != 0 || turn.FoundationRootOperator is not null ||
            row.Suspended || current.Suspended || turn.Consumed.Count is < 1 or > 2 ||
            turn.Consumed.Distinct().Count() != turn.Consumed.Count) throw RootShape();
        var jobs = JobRegistry.Read(current.Jobs);
        if (jobs.Count == 0 || !RootMultiTimedJobsEnabled && jobs.Count != 1) throw RootShape();
        var ids = turn.Consumed.Select(StoredJobId).ToArray();
        await using var owned = pinnedScope is null ? create() : null;
        var db = pinnedScope ?? owned!;
        var rows = await db.Messages.AsNoTracking().Where(message => message.Target == root.Actor && message.Partition == root.Partition &&
            message.InboxScope == RootTimedJobScope && !message.Done && ids.Contains(message.Id)).OrderBy(message => message.Seq).ToListAsync(token);
        var inputs = rows.Select(DecodeRootTimedRow).ToArray();
        if (!SameInputs(inputs, turn.Consumed)) return null;

        var completion = turn.FoundationRootJobCompletion;
        string[]? settledJobs = null;
        if (inputs is [var recorded])
        {
            if (!recorded.FoundationJobResult || recorded.Read<JobFinished>() is not { } result || completion is not null ||
                !jobs.Remove(new(result.Key, recorded.JobGeneration))) throw RootShape();
            var survivors = JobRegistry.Write(jobs);
            if (RootMultiTimedJobsEnabled && turn.FoundationCascade is { } cascade)
            {
                if (row.Status is not (InstanceStatus.Finished or InstanceStatus.Faulted) ||
                    cascade is not { Entries.Children.IsEmpty: true, Entries.Jobs.IsEmpty: false, Input: null } ||
                    !jobs.SequenceEqual(cascade.Entries.Jobs) || row.Jobs is not null || wires.Length != 0 ||
                    row.NextJobGeneration != current.NextJobGeneration) throw RootShape();

                // The normal timed-input write consumes the authenticated result. The assignment qualification
                // discharges the other jobs through its bounded cascade. Older profiles remove them here.
                if (!db.UsesRootWorkerAssignments)
                {
                    settledJobs = await db.Messages.AsNoTracking().Where(message => message.Target == root.Actor &&
                        message.Partition == root.Partition && message.InboxScope == RootTimedJobScope && !message.Done &&
                        !ids.Contains(message.Id)).Select(message => message.Id).ToArrayAsync(token);
                    if (settledJobs.Length == 0) throw RootShape();
                }
            }
            else if (RootTimedJobPreviewEnabled && turn.Sent.Count != 0)
            {
                // A result frees only the registration it names. Survivors keep their original tickets.
                RequireRootTimedIssuance(turn, row);
                ValidateRootJobChange(current with { Jobs = survivors }, row, [], turn.Sent, null, timed: true);
            }
            else if (row.Jobs != survivors || wires.Length != 0 || row.NextJobGeneration != current.NextJobGeneration ||
                survivors is not null && row.Status != InstanceStatus.Running)
                throw RootShape();
        }
        else
        {
            if (turn.FoundationCascade is not null || inputs is not [var deadline, var original] ||
                RootJobTicket.Read(original, row.Id, row.Model, timed: true) is not { } ticket ||
                !jobs.Contains(new(ticket.Key, original.JobGeneration)) || deadline != RootJobTicket.Deadline(row.Id, ticket) ||
                row.Status != InstanceStatus.Running || state != current.State || row.StateVersion != current.StateVersion ||
                row.Jobs != current.Jobs || row.NextJobGeneration != current.NextJobGeneration || turn.FoundationHeader is not null || turn.Journal is not null ||
                turn.FoundationSelfRecalls is not null ||
                turn.Sent is not [var emitted]) throw RootShape();
            var payload = Json.Write(new JobFinished(ticket.Key, null, "timeout"));
            if (completion is not null)
            {
                if (completion is not { Original.HasIssuedTicket: true, Result.HasIssuedTicket: true, PublishedAt: >= 0 } ||
                    completion.PublishedAt >= ticket.Deadline || completion.Original.WithoutTicketAuthority() != original ||
                    !RootJobTicket.MatchesCompletion(completion.Original, completion.Result, ticket.Key)) throw RootShape();
                payload = completion.Result.Payload!;
            }
            if (emitted != RootJobTicket.RecordedResult(row.Id, ticket.Key, original.JobGeneration, payload)) throw RootShape();
        }

        var header = row.FoundationDispatchHeader!.Header;
        var prepared = PrepareRootTurn(root.Tenant, root.Reference, current, inputs, fence, row.Status, state, row.StateVersion,
            header.TypeData, header.Labels, turn.Journal, recalls: turn.FoundationSelfRecalls?.Select(key => key.Id).ToArray(),
            jobState: new(row.Jobs, row.NextJobGeneration), jobCompletion: completion, timedJob: true, settledJobs: settledJobs);
        return prepared with { JournalTurn = prepared.JournalTurn! with { Sent = wires } };
    }

    internal static async Task<bool> ConsumeRootTimedInputsAsync(KernelDb db, CreationAddress actor, Message[] expected,
        RootJobCompletion? completion, CancellationToken token)
    {
        if (!db.UsesRootTimedJobSettlement) return false;
        var ids = expected.Select(message => StoredJobId(message.InboxKey)).ToArray();
        var statements = RootSelfStatements.For(db);
        var rows = await statements.ReadTimedInputsAsync(db, actor, ids, token);
        if (!rows.Select(DecodeRootTimedRow).SequenceEqual(expected)) return false;
        if (expected is [{ Due: { } deadline }, _] && completion is null &&
            !await statements.IsDueAsync(db, deadline, token))
            return false;
        return await DeleteRootTimedRowsAsync(db, actor, ids, token);
    }

    internal static async Task<bool> DeleteRootTimedRowsAsync(KernelDb db, CreationAddress actor, string[] ids, CancellationToken token)
    {
        // The protection references the message, so it goes first. A refusal rolls both back.
        await ReleaseProtectedTimedJobsAsync(db, actor.Id, ids, token);
        return await RootSelfStatements.For(db).DeleteTimedInputsAsync(db, actor, ids, token) == ids.Length;
    }
}
