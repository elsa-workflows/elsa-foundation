using System.Net;
using System.Threading.Channels;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Actors.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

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

        Assert.Equal(["0", "1"], run.ServiceCalls.Select(call => call.LostAttempts));
        Assert.Single(run.ServiceCalls.Select(call => call.EffectKey).Distinct());
    }

    [Theory]
    [InlineData(CallService.Type)]
    [InlineData(RequestServiceCall.Type)]
    public async Task A_job_that_loses_too_many_attempts_fails_without_running_again(string activity)
    {
        var scheduler = new Scheduler();
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.OK, activity: activity, dispatcher: scheduler, holdCalls: true,
            lostJobAttempts: 2);
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            using var stop = new CancellationTokenSource();
            var running = run.Runner.RunAsync((await scheduler.NextAsync()).Reference, stop.Token);
            await run.Receiver.WaitForAsync(calls => calls.Length == attempt);
            await stop.CancelAsync();
            await running;
        }
        run.Receiver.ReleaseAll();

        await run.Runner.RunAsync((await scheduler.NextAsync()).Reference, CancellationToken.None);

        Assert.Equal((ActorStatus.Faulted, "job.lost"), await run.WaitForEndAsync());
        Assert.Equal(2, run.ServiceCalls.Length);
    }

    [Fact]
    public async Task A_job_that_the_scheduler_refuses_is_offered_again()
    {
        var scheduler = new Scheduler { Refusals = 1 };
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.OK, dispatcher: scheduler);

        await run.Runner.RunAsync((await scheduler.NextAsync()).Reference, CancellationToken.None);

        Assert.Equal("0", Assert.Single(run.ServiceCalls).LostAttempts);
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
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task A_scheduler_runs_a_job_on_another_host()
    {
        await using var hosts = await TwoHosts.StartAsync(pools: null);
        var delivery = await hosts.Scheduler.NextAsync();
        Assert.Equal("default", delivery.Pool);
        await Assert.ThrowsAsync<InvalidOperationException>(() => hosts.RunOnTwoAsync(delivery));
        await hosts.StartTwoAsync();

        await hosts.RunOnTwoAsync(delivery);

        Assert.Equal(["two"], hosts.Receiver.Calls.Select(call => call.Node));
        Assert.Equal("Elsa.SendHttpRequest", (await hosts.Scheduler.NextAsync()).JobName);
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task A_scheduler_cannot_run_a_job_on_a_host_outside_its_pool()
    {
        await using var hosts = await TwoHosts.StartAsync(pools: ["default", "mail"]);
        var delivery = await hosts.Scheduler.NextAsync();
        Assert.Equal("mail", delivery.Pool);
        await hosts.StartTwoAsync();

        await Assert.ThrowsAsync<InvalidOperationException>(() => hosts.RunOnTwoAsync(delivery));
        await hosts.RunOnOneAsync(delivery);

        Assert.Equal(["one"], hosts.Receiver.Calls.Select(call => call.Node));
    }

    /// <summary>Host one offers the call of the service to the scheduler. Host two starts later, and is in the default pool alone.</summary>
    private sealed class TwoHosts(ServerTestDatabase database, EngineWorkerClusterTests.HeldReceiver receiver, CancellationTokenSource deadline) : IAsyncDisposable
    {
        private readonly List<WebApplication> _hosts = [];
        internal Scheduler Scheduler { get; } = new();
        internal EngineWorkerClusterTests.HeldReceiver Receiver => receiver;

        /// <param name="pools">The pools of host one. When it names some, the service has the pool "mail".</param>
        internal static async Task<TwoHosts> StartAsync(string[]? pools)
        {
            ServerTestDatabase.RequireServer();
            var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var hosts = new TwoHosts(await ServerTestDatabase.CreateAsync("job_dispatcher", deadline.Token),
                await EngineWorkerClusterTests.HeldReceiver.StartAsync(() => TimeSpan.Zero, deadline.Token), deadline);
            hosts.Receiver.ReleaseAll();
            await hosts.StartOneAsync(new("one", hosts.Database, Pools: pools, ServicePool: pools is null ? null : "mail"));
            return hosts;
        }

        private string Database => database.ConnectionString;

        private async Task StartOneAsync(EngineWorkerClusterNode.Settings settings)
        {
            await EngineWorkerClusterNode.PublishAsync(settings, [EngineWorkerClusterNode.ServiceCall("jobs", Receiver.Address, PersistenceMode.Balanced)], deadline.Token);
            _hosts.AddRange([EngineWorkerClusterNode.Build(settings, Scheduler), EngineWorkerClusterNode.Build(settings with { Name = "two", Pools = null }, Scheduler)]);
            await Shell(0).StartAsync(deadline.Token);
            await _hosts[0].StartAsync(deadline.Token);
            using var http = new HttpClient { BaseAddress = new(_hosts[0].Urls.Single()) };
            await EngineWorkerClusterNode.ExecuteAsync(http, "jobs", deadline.Token);
        }

        internal Task StartTwoAsync() => Shell(1).StartAsync(deadline.Token);
        internal Task RunOnOneAsync(JobDelivery delivery) => RunAsync(0, delivery);
        internal Task RunOnTwoAsync(JobDelivery delivery) => RunAsync(1, delivery);

        private Task RunAsync(int host, JobDelivery delivery) => _hosts[host].Services.GetRequiredService<IJobRunner>().RunAsync(delivery.Reference, deadline.Token);
        private EngineShellRuntime Shell(int host) => _hosts[host].Services.GetRequiredService<EngineShellRuntime>();

        public async ValueTask DisposeAsync()
        {
            await Task.WhenAll(Enumerable.Range(0, _hosts.Count).Select(host => Shell(host).StopAsync(CancellationToken.None)));
            foreach (var host in _hosts) await host.DisposeAsync();
            await Receiver.DisposeAsync();
            await database.DisposeAsync();
            deadline.Dispose();
        }
    }

    [Fact]
    public async Task The_time_limit_of_a_job_leaves_out_its_wait_for_a_host()
    {
        var timeLimit = TimeSpan.FromSeconds(3);
        var scheduler = new Scheduler();
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.OK, activity: RequestServiceCall.Type, dispatcher: scheduler,
            timeLimit: timeLimit);
        var delivery = await scheduler.NextAsync();

        await Task.Delay(timeLimit + TimeSpan.FromMilliseconds(500));
        await run.Runner.RunAsync(delivery.Reference, CancellationToken.None);
        await run.Runner.RunAsync((await scheduler.NextAsync()).Reference, CancellationToken.None);

        Assert.Equal(ActorStatus.Finished, (await run.WaitForEndAsync()).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_attempt_ends_at_the_time_limit_of_its_job(bool detached)
    {
        var scheduler = new Scheduler();
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.OK, activity: RequestServiceCall.Type, detached: detached,
            dispatcher: scheduler, holdCalls: true, timeLimit: TimeSpan.FromMilliseconds(500));
        var delivery = await scheduler.NextAsync();
        while (delivery.JobName != "fixture.service-call") delivery = await scheduler.NextAsync();

        await run.Runner.RunAsync(delivery.Reference, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Single(run.ServiceCalls);
        if (!detached) Assert.Equal((ActorStatus.Faulted, "hosted.work-timeout"), await run.WaitForEndAsync());
    }

    [Fact]
    public async Task A_second_wait_limits_how_long_an_activity_waits_for_its_job()
    {
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.OK, activity: RequestServiceCall.Type, dispatcher: new Scheduler(),
            totalLimit: TimeSpan.FromMilliseconds(500));

        Assert.Equal((ActorStatus.Faulted, "service.too-late"), await run.WaitForEndAsync());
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
