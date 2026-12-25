using System.Collections.Concurrent;
using System.Diagnostics;
using Elsa.ActorFoundation.Hosting;
using Elsa.Workflows.Runtime.KernelHosting;
using Kernel.Foundation.Contracts;
using Kernel.WorkflowActor;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

public sealed class KernelRetentionWorkerTests
{
    private static readonly BoundScope Tenant = EmbeddedTenant.Bind("default");

    [Fact]
    public async Task Deletes_cancelled_and_faulted_runs_while_finished_runs_keep_coming()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var offered = new ConcurrentDictionary<ActorRef, bool>();
        var pass = new RetentionPass(new EndlessFinishedRuns(), "workflow", _ => TimeSpan.Zero, (_, run, _, _) =>
        {
            offered[run] = true;
            if (offered.ContainsKey(new("Cancelled")) && offered.ContainsKey(new("Faulted"))) stop.Cancel();
            return new(new Admission(AdmissionOutcome.Accepted, run));
        }, async (_, _, _) => await Task.Yield());
        var worker = new KernelRetentionWorker(pass, Tenant, _ => new(true), _ => new(true), () => { }, NullLogger<KernelRetentionWorker>.Instance);

        await worker.RunAsync(stop.Token);

        Assert.Contains(new ActorRef("Cancelled"), offered.Keys);
        Assert.Contains(new ActorRef("Faulted"), offered.Keys);
    }

    [Fact]
    public async Task Waits_for_every_run_of_a_group()
    {
        var reads = new RunsDeletedAfter(new() { [new("slow")] = 3, [new("fast")] = 0 });

        await KernelRetentionWorker.WaitUntilDeletedAsync(reads, Tenant, [new("slow"), new("fast")], CancellationToken.None);

        Assert.Equal(0, reads.Left(new("slow")));
    }

    [Fact]
    public async Task Stops_waiting_for_runs_that_stay()
    {
        ActorRef[] runs = [.. Enumerable.Range(0, 10).Select(number => new ActorRef($"run-{number}"))];
        var reads = new RunsDeletedAfter(runs.ToDictionary(run => run, _ => int.MaxValue));

        var started = Stopwatch.GetTimestamp();
        await KernelRetentionWorker.WaitUntilDeletedAsync(reads, Tenant, runs, CancellationToken.None);

        // One second for all runs together. One second for each would take ten.
        Assert.InRange(Stopwatch.GetElapsedTime(started), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(8));
    }

    private static ActorView Ended(string id, ActorStatus status) =>
        new(new(new(id), "workflow", Tenant.Tenant, status, null, null, 1, "{}", new Dictionary<string, string>()), "selection", null, 2);

    private abstract class Reads : IActorReads
    {
        public virtual ValueTask<ActorView?> GetAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public virtual ValueTask<Page<ActorView>> ListAsync(BoundScope scope, ActorQuery query, PageToken? from = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<Page<JournalEntry>> TailAsync(BoundScope scope, ActorRef actor, PageToken? from = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<Page<DeliveryView>> InboxAsync(BoundScope scope, ActorRef actor, PageToken? from = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    // One cancelled run, one faulted run, and one more finished run on every page.
    private sealed class EndlessFinishedRuns : Reads
    {
        private int _page;

        public override ValueTask<Page<ActorView>> ListAsync(BoundScope scope, ActorQuery query, PageToken? from = null, CancellationToken cancellationToken = default)
        {
            var status = query.Status!.Value;
            var next = status is ActorStatus.Finished ? new PageToken($"{++_page}") : (PageToken?)null;
            return new(new Page<ActorView>([Ended($"{status}{next?.Value}", status)], next, 2));
        }
    }

    private sealed class RunsDeletedAfter(Dictionary<ActorRef, int> looks) : Reads
    {
        internal int Left(ActorRef run) => looks[run];

        public override ValueTask<ActorView?> GetAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default) =>
            new(looks[actor] == 0 ? null : Ended($"{actor.Id}{looks[actor]--}", ActorStatus.Finished));
    }
}
