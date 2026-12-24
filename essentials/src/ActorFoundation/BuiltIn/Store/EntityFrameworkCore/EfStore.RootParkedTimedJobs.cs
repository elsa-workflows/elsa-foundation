using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    // One immutable proof per live registry entry. A current pair can become just its declared result without
    // rewriting the Park or checkpoint. References still pin the exact physical envelopes in either state.
    internal sealed record ParkedTimedJob(long Generation, string Result, string? Ticket, string? Deadline);

    private static ParkedTimedJob JobMembership(string actor, JobRegistration job, bool paired) => new(job.Generation,
        JobResultId(actor, job),
        paired ? StoredJobId(InboxKey.Ticket(actor, job.Key, 1, job.Generation)) : null,
        paired ? StoredJobId(RootJobTicket.Deadline(actor, job.Key, job.Generation, 1).InboxKey) : null);

    private static string JobResultId(string actor, JobRegistration job) =>
        StoredJobId(InboxKey.JobResult(actor, job.Key, 1, job.Generation));

    // The jobs that go on beside a result that the Park consumed. Recover keeps exactly these registrations.
    internal static string? WithoutConsumedJob(string? registry, string actor, string? consumedId) => consumedId is null ? registry
        : JobRegistry.Write(JobRegistry.Read(registry).FindAll(job => JobResultId(actor, job) != consumedId));

    private static List<JobRegistration>? ParkedRegistry(string? registry)
    {
        var jobs = JobRegistry.Read(registry);
        return jobs.Count is > 0 and <= InMemoryStore.MaxRestoreWaits && jobs.All(job => job is { Key.Length: > 0, Generation: >= 0 and < long.MaxValue }) &&
            jobs.Select(job => job.Generation).Distinct().Count() == jobs.Count &&
            jobs.Select(job => job.Key).Distinct(StringComparer.Ordinal).Count() == jobs.Count ? jobs : null;
    }

    private static async Task<LiveRootJob?> PrepareParkedTimedJobsAsync(KernelDb db, string actor, int partition,
        string model, string? registry, CancellationToken token)
    {
        if (ParkedRegistry(registry) is not { } jobs) return null;
        var statements = RootLiveJobStatements.For(db);
        var members = new List<ParkedTimedJob>(jobs.Count);
        var ids = new List<string>();
        foreach (var job in jobs)
        {
            var rows = await statements.ReadLiveAsync(db, actor, partition, job.Generation, token);
            var member = JobMembership(actor, job, paired: rows.Length == 2);
            if (!TryReadParkedMember(rows, actor, model, job, member)) return null;
            members.Add(member);
            ids.AddRange(rows.Select(row => row.Id));
        }
        return new(Json.Write(members), [.. ids]);
    }

    private static bool TryReadParkedMember(MessageEntity[] rows, string actor, string model,
        JobRegistration job, ParkedTimedJob member)
    {
        try
        {
            if (rows is [var result] && result.Id == member.Result)
                return DecodeRootTimedRow(result).Read<JobFinished>().Key == job.Key;
            if (rows is not [var deadline, var ticket] || deadline.Id != member.Deadline || ticket.Id != member.Ticket ||
                deadline.Seq >= ticket.Seq) return false;
            var original = DecodeRootTimedRow(ticket);
            return RootJobTicket.Read(original, actor, model, timed: true) is { } issued && issued.Key == job.Key &&
                DecodeRootTimedRow(deadline) == RootJobTicket.Deadline(actor, issued);
        }
        catch (Exception error) when (error is JsonException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    private static ParkedTimedJob[]? ReadParkedMembership(string proof, string actor, List<JobRegistration> jobs)
    {
        try
        {
            var members = Json.Read<ParkedTimedJob[]>(proof);
            if (members is null || members.Length != jobs.Count) return null;
            for (var index = 0; index < members.Length; index++)
            {
                if (members[index] is not { } member ||
                    member != JobMembership(actor, jobs[index], paired: member.Ticket is not null)) return null;
            }
            return members;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<LiveRootJob?> ReadParkedTimedJobsAsync(KernelDb db, string actor, int partition,
        string registry, string proof, CancellationToken token)
    {
        if (ParkedRegistry(registry) is not { } jobs || ReadParkedMembership(proof, actor, jobs) is not { } members)
            return null;
        var ids = new List<string>();
        foreach (var member in members)
        {
            var rows = await RootLiveJobStatements.For(db).ReadLiveMetadataAsync(db, actor, partition, member.Generation, token);
            if (DescribeLiveRootJob(rows) is not { } live ||
                !(live.Ids is [var result] && result == member.Result ||
                  live.Ids is [var ticket, var deadline] && ticket == member.Ticket && deadline == member.Deadline))
                return null;
            ids.AddRange(live.Ids);
        }
        return new(proof, [.. ids]);
    }
}
