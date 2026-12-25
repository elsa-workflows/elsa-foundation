using System.Net;
using System.Threading.Channels;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Kernel.Foundation.Contracts;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>Another scheduler starts the background jobs, through the public contracts alone.</summary>
public sealed class JobDispatcherTests
{
    [Theory]
    [InlineData(CallService.Type, false, CallService.Type)]
    [InlineData(RequestServiceCall.Type, false, "fixture.service-call")]
    [InlineData(RequestServiceCall.Type, true, "fixture.service-call")]
    public async Task A_scheduler_runs_each_kind_of_job_under_its_own_name(string activity, bool detached, string expectedName)
    {
        var scheduler = new Scheduler();
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.OK, activity: activity, detached: detached, dispatcher: scheduler);

        // A detached job and the activity after it wait at the same time, in any order.
        var deliveries = new List<JobDelivery>();
        for (var index = 0; index < 2; index++)
        {
            deliveries.Add(await scheduler.NextAsync());
            await run.Runner.RunAsync(deliveries[index].Reference, CancellationToken.None);
        }

        Assert.Equal(ActorStatus.Finished, (await run.WaitForEndAsync()).Status);
        Assert.Equal(new[] { expectedName, "Elsa.SendHttpRequest" }.Order(), deliveries.Select(delivery => delivery.JobName).Order());
        Assert.Equal(["downstream", "service"], run.Receiver.Calls.Select(call => call.Branch).Order());
    }

    [Fact]
    public async Task A_scheduler_that_repeats_a_job_does_not_run_it_again()
    {
        var scheduler = new Scheduler();
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.OK, dispatcher: scheduler);
        var delivery = await scheduler.NextAsync();

        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => run.Runner.RunAsync(delivery.Reference, CancellationToken.None)));
        await run.Runner.RunAsync((await scheduler.NextAsync()).Reference, CancellationToken.None);
        await run.WaitForEndAsync();
        await run.Runner.RunAsync(delivery.Reference, CancellationToken.None);

        Assert.Single(run.ServiceCalls);
    }

    [Fact]
    public async Task A_failed_job_comes_back_for_its_next_attempt()
    {
        var scheduler = new Scheduler();
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.ServiceUnavailable, dispatcher: scheduler);

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            await run.Runner.RunAsync((await scheduler.NextAsync()).Reference, CancellationToken.None);
            Assert.Equal(attempt, run.ServiceCalls.Length);
        }

        Assert.Equal(ActorStatus.Faulted, (await run.WaitForEndAsync()).Status);
        Assert.Single(run.ServiceCalls.Select(call => call.EffectKey).Distinct());
    }

    [Fact]
    public async Task A_job_that_the_scheduler_stops_is_offered_again()
    {
        var scheduler = new Scheduler();
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.OK, dispatcher: scheduler, holdCalls: true);
        var stopped = await scheduler.NextAsync();
        using var stop = new CancellationTokenSource();
        var attempt = run.Runner.RunAsync(stopped.Reference, stop.Token);
        await run.Receiver.WaitForAsync(calls => calls.Length == 1);

        await stop.CancelAsync();
        await attempt;
        run.Receiver.ReleaseAll();
        var next = await scheduler.NextAsync();
        await run.Runner.RunAsync(stopped.Reference, CancellationToken.None);
        Assert.Single(run.ServiceCalls);
        await run.Runner.RunAsync(next.Reference, CancellationToken.None);

        Assert.Equal(2, run.ServiceCalls.Length);
        Assert.Single(run.ServiceCalls.Select(call => call.EffectKey).Distinct());
    }

    [Fact]
    public async Task A_job_that_the_scheduler_refuses_is_offered_again()
    {
        var scheduler = new Scheduler { Refusals = 1 };
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.OK, dispatcher: scheduler);

        await run.Runner.RunAsync((await scheduler.NextAsync()).Reference, CancellationToken.None);

        Assert.Single(run.ServiceCalls);
    }

    [Fact]
    public async Task A_job_runs_while_the_scheduler_has_no_room_for_the_next_one()
    {
        var scheduler = new Scheduler(room: 1);
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.OK, activity: RequestServiceCall.Type, detached: true,
            dispatcher: scheduler, jobsPerHost: 1);
        // The detached job and the one of the next activity wait at the same time.
        await scheduler.WaitForCallsAsync(2);

        for (var job = 0; job < 2; job++)
        {
            await run.Runner.RunAsync((await scheduler.PeekAsync()).Reference, CancellationToken.None);
            await scheduler.NextAsync();
        }

        Assert.Equal(ActorStatus.Finished, (await run.WaitForEndAsync()).Status);
    }

    [Fact]
    public async Task A_host_stops_while_the_scheduler_hangs()
    {
        using var hang = new ManualResetEventSlim();
        var scheduler = new HangingScheduler(hang);
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.OK, dispatcher: scheduler);
        await scheduler.Called.WaitAsync(TimeSpan.FromSeconds(20));

        try { await run.StopHostAsync().WaitAsync(TimeSpan.FromSeconds(8)); }
        finally { hang.Set(); }
    }

    [Fact]
    public async Task A_job_of_a_cancelled_workflow_does_not_start()
    {
        var scheduler = new Scheduler();
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.OK, dispatcher: scheduler);
        var delivery = await scheduler.NextAsync();

        await run.CancelAsync();
        await run.WaitForEndAsync();
        await run.Runner.RunAsync(delivery.Reference, CancellationToken.None);

        Assert.Empty(run.ServiceCalls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{}")]
    [InlineData("job-1")]
    public async Task A_text_that_is_no_reference_is_refused(string reference)
    {
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.OK, dispatcher: new Scheduler());

        await Assert.ThrowsAsync<ArgumentException>(() => run.Runner.RunAsync(reference, CancellationToken.None));
    }

    /// <summary>The host that takes a job from the database is not the one on which the scheduler starts it.</summary>
    [SkippableFact]
    public async Task A_scheduler_runs_a_job_on_another_host()
    {
        PostgresTestDatabase.RequireServer();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        await using var database = await PostgresTestDatabase.CreateAsync("job_dispatcher", deadline.Token);
        await using var receiver = await KernelWorkerClusterTests.HeldReceiver.StartAsync(() => TimeSpan.Zero, deadline.Token);
        receiver.ReleaseAll();
        var settings = new KernelWorkerClusterNode.Settings("one", database.ConnectionString);
        await KernelWorkerClusterNode.PublishAsync(settings,
            [KernelWorkerClusterNode.ServiceCall("jobs", receiver.Address, PersistenceMode.Balanced)], deadline.Token);
        var scheduler = new Scheduler();
        await using var one = KernelWorkerClusterNode.Build(settings, scheduler);
        await using var two = KernelWorkerClusterNode.Build(settings with { Name = "two" }, scheduler);
        var shells = new[] { one, two }.Select(host => host.Services.GetRequiredService<KernelShellRuntime>()).ToArray();
        var runner = two.Services.GetRequiredService<IJobRunner>();
        await shells[0].StartAsync(deadline.Token);
        await one.StartAsync(deadline.Token);
        try
        {
            using var http = new HttpClient { BaseAddress = new(one.Urls.Single()) };
            await KernelWorkerClusterNode.ExecuteAsync(http, "jobs", deadline.Token);
            var delivery = await scheduler.NextAsync();
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RunAsync(delivery.Reference, deadline.Token));
            await shells[1].StartAsync(deadline.Token);

            await runner.RunAsync(delivery.Reference, deadline.Token);

            Assert.Equal(["two"], receiver.Calls.Select(call => call.Node));
            Assert.Equal("Elsa.SendHttpRequest", (await scheduler.NextAsync()).JobName);
        }
        finally { await Task.WhenAll(shells.Select(shell => shell.StopAsync(CancellationToken.None))); }
    }

    private sealed class HangingScheduler(ManualResetEventSlim hang) : IJobDispatcher
    {
        private readonly TaskCompletionSource _called = new();

        internal Task Called => _called.Task;

        public ValueTask DispatchAsync(JobDelivery delivery, CancellationToken cancellationToken)
        {
            _called.TrySetResult();
            hang.Wait(CancellationToken.None);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Scheduler(int room = 100) : IJobDispatcher
    {
        private readonly Channel<JobDelivery> _deliveries = Channel.CreateBounded<JobDelivery>(room);

        private readonly SemaphoreSlim _calls = new(0);

        internal int Refusals { get; set; }

        public ValueTask DispatchAsync(JobDelivery delivery, CancellationToken cancellationToken)
        {
            _calls.Release();
            return Refusals-- > 0 ? throw new IOException("The scheduler is away.") : _deliveries.Writer.WriteAsync(delivery, cancellationToken);
        }

        internal async Task WaitForCallsAsync(int count)
        {
            for (var call = 0; call < count; call++) Assert.True(await _calls.WaitAsync(TimeSpan.FromSeconds(20)));
        }

        internal async Task<JobDelivery> PeekAsync()
        {
            await _deliveries.Reader.WaitToReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));
            Assert.True(_deliveries.Reader.TryPeek(out var delivery));
            return delivery;
        }

        internal Task<JobDelivery> NextAsync() => _deliveries.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));
    }
}
