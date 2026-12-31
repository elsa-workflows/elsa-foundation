using System.Diagnostics.Metrics;
using Elsa.Actors.Metrics;

namespace Elsa.Actors.Persistence.Conformance.Jobs;

public static partial class WorkerStagedWakeChecks
{
    /// <summary>What the host learns about a pool that it is in, and about one that it only watches.</summary>
    private static async Task VerifyQueueWatchAsync()
    {
        const string own = "own", other = "other";
        var clock = new ManualClock();
        var changes = new List<JobQueueState>();
        var counts = new Dictionary<string, WorkerJobCount> { [own] = new(0, 0), [other] = new(0, 0) };
        var watch = new JobQueueWatch([Tenant], [own], [other], jobsPerHost: 2, jobsPerWorkflow: 3, changes.Add, clock);

        // Two shells watch the same pool, and one of them has no jobs there.
        var idle = new JobQueueWatch([Tenant], [own], [other], jobsPerHost: 2, jobsPerWorkflow: 3, _ => { }, clock);
        using var meter = new Meter("stranded");
        var metric = new StrandedJobs(meter);
        metric.Add(watch);
        metric.Add(idle);
        long? stranded = null;
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, reader) => { if (instrument.Meter == meter) reader.EnableMeasurementEvents(instrument); };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) => { if (tags is [{ Key: "pool", Value: other }]) stranded = value; });
        listener.Start();

        counts[own] = new(8, 2);
        Check(await LookAfterAsync(0) is [], "a queue is not full before the pickup has been busy for a while");
        Check(await LookAfterAsync(2) is [{ Pool: own, IsFull: true, IsStuck: false }], "a busy pickup and four waiting jobs for each running one fill the queue");
        Check(await LookAfterAsync(60) is [], "a queue that this host works on is never stuck");
        watch.Idle(new(Tenant, own));
        Check(await LookAfterAsync(1) is [{ Pool: own, IsFull: false }], "a pickup without work ends it");

        counts[other] = new(8, 0);
        Check(await LookAfterAsync(1) is [], "another pool is counted every 10 seconds");
        Check(await LookAfterAsync(10) is [{ Pool: other, IsFull: true, IsStuck: false }], "the numbers alone fill the queue of another pool");
        counts[other] = new(1, 0);
        Check(await LookAfterAsync(10) is [{ Pool: other, IsFull: false, IsStuck: false }], "a queue below half its limit has room");
        Check(await LookAfterAsync(50) is [{ Pool: other, IsStuck: true }], "a job that waits for a minute while none runs is stuck");
        Check(ReadStranded() == 1, "the metric counts the jobs of a pool that stands still");
        Check(await LookAfterAsync(60) is [], "the host learns it once");
        counts[other] = new(1, 1);
        Check(await LookAfterAsync(10) is [{ Pool: other, IsStuck: false }], "a running job ends it");
        Check(ReadStranded() == 0, "the metric goes back when a job runs");
        counts[other] = new(1, 0);
        Check(await LookAfterAsync(59) is [], "the minute starts when the last job ended");
        await LookAfterAsync(60);
        Check(ReadStranded() == 1, "the pool stands still again");
        metric.Remove(watch);
        Check(ReadStranded() == 0, "a watch that ends takes its jobs out of the metric");

        long? ReadStranded()
        {
            stranded = null;
            listener.RecordObservableInstruments();
            return stranded;
        }

        async Task<JobQueueState[]> LookAfterAsync(int seconds)
        {
            changes.Clear();
            clock.Seconds += seconds;
            await watch.LookAsync((queue, _, jobsPerWorkflow, _) =>
            {
                Check(jobsPerWorkflow == (queue.Pool == other ? 3 : null), "only for another pool the count leaves out what no worker could start");
                return Task.FromResult(counts[queue.Pool]);
            }, CancellationToken.None);
            return [.. changes];
        }
    }

    private sealed class ManualClock : TimeProvider
    {
        internal long Seconds { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }
}
