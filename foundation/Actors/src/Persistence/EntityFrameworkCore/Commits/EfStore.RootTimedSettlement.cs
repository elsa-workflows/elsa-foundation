using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

internal sealed partial class EfStore
{
    internal async ValueTask<long> ReadRootTimedJobPublicationTimeAsync(CancellationToken token)
    {
        await using var db = create();
        return await EngineDialect.For(db).ReadTimeAsync(db, token);
    }

    private static string? DeadlineActor(InboxKey key)
    {
        if (key.Scope != -1 || key.Match is not null || !key.Id.StartsWith('c')) return null;
        var split = key.Id.IndexOf('_');
        if (split < 2 || !int.TryParse(key.Id.AsSpan(1, split - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var length) ||
            length <= 0 || length > key.Id.Length - split - 1) return null;
        var actor = key.Id.Substring(split + 1, length);
        var prefix = CreationAddress.Origin(actor, 1) + "#job-deadline:";
        return key.Id.StartsWith(prefix, StringComparison.Ordinal) &&
            long.TryParse(key.Id.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var generation) &&
            key.Id == JobDeadline.TimerId(actor, 1, generation) ? actor : null;
    }

    internal static Message DecodeRootTimedRow(MessageEntity row)
    {
        if (row.Kind == Kinds.Job) return DecodeRootJob(row);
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
        if (sent.Count != 0 && (row.Status == InstanceStatus.Faulted || !RootJobTicket.StartsTimedJobs(sent, row.Id, row.Model, true)))
            throw RootShape();
    }
}
