using System.Net;
using Elsa.Activities;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Engine.Durable;
using Elsa.Actors.Core;
using Elsa.Workflows.Engine.Model;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>A background activity that fails runs again when its module and the host allow it. The cluster tests cover a lost host.</summary>
public sealed class JobRetryTests
{
    [Fact]
    public async Task A_job_runs_again_with_the_same_effect_key_until_it_succeeds()
    {
        await using var run = await ServiceCallRun.StartAsync((_, earlier) => earlier < 2 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);

        Assert.Equal(ActorStatus.Finished, (await run.WaitForEndAsync()).Status);

        var attempts = run.ServiceCalls;
        Assert.Equal(3, attempts.Length);
        Assert.Single(attempts.Select(call => call.EffectKey).Distinct());
        Assert.Single(run.Receiver.Calls, call => call.Branch == "downstream");
    }

    [Fact]
    public async Task A_host_that_is_told_to_stop_finishes_its_job_and_takes_no_other()
    {
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.OK, holdCalls: true);
        await run.Receiver.WaitForAsync(calls => calls.Length == 1);

        run.AnnounceStop();
        run.Receiver.ReleaseAll();
        await run.WaitForNextJobAsync();

        // A host that still took jobs would have sent the request of the next one by now.
        await Task.Delay(TimeSpan.FromMilliseconds(500));
        Assert.Equal("service", Assert.Single(run.Receiver.Calls).Branch);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_job_that_a_module_registers_runs_again_with_the_same_effect_key(bool detached)
    {
        await using var run = await ServiceCallRun.StartAsync((_, earlier) => earlier < 2 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK,
            activity: RequestServiceCall.Type, detached: detached);

        Assert.Equal(ActorStatus.Finished, (await run.WaitForEndAsync()).Status);

        await run.Receiver.WaitForAsync(calls => calls.Count(call => call.Branch == "service") == 3);
        Assert.Single(run.ServiceCalls.Select(call => call.EffectKey).Distinct());
        Assert.Single(run.Receiver.Calls, call => call.Branch == "downstream");
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, 3)]
    [InlineData(HttpStatusCode.BadRequest, 1)]
    public async Task The_last_failure_of_a_registered_job_faults_the_workflow(HttpStatusCode answer, int expectedCalls)
    {
        await using var run = await ServiceCallRun.StartAsync((_, _) => answer, activity: RequestServiceCall.Type);

        Assert.Equal(ActorStatus.Faulted, (await run.WaitForEndAsync()).Status);
        Assert.Equal(expectedCalls, run.ServiceCalls.Length);
    }

    [Fact]
    public async Task A_job_that_did_its_work_does_not_run_again_when_its_result_cannot_be_saved()
    {
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.PartialContent, activity: RequestServiceCall.Type);

        Assert.Equal(ActorStatus.Faulted, (await run.WaitForEndAsync()).Status);
        Assert.Single(run.ServiceCalls);
    }

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable, null, 3)]
    [InlineData(HttpStatusCode.ServiceUnavailable, 2, 2)]
    [InlineData(HttpStatusCode.ServiceUnavailable, 1, 1)]
    [InlineData(HttpStatusCode.BadRequest, null, 1)]
    public async Task The_last_failure_faults_the_workflow(HttpStatusCode answer, int? jobAttempts, int expectedCalls)
    {
        await using var run = await ServiceCallRun.StartAsync((_, _) => answer, jobAttempts);

        var ended = await run.WaitForEndAsync();

        Assert.Equal((ActorStatus.Faulted, "service." + answer), ended);
        Assert.Equal(expectedCalls, run.ServiceCalls.Length);
    }

    [Fact]
    public async Task A_cancelled_workflow_does_not_run_its_failed_job_again()
    {
        await using var run = await ServiceCallRun.StartAsync((_, _) => HttpStatusCode.ServiceUnavailable, retryDelay: TimeSpan.FromSeconds(2));
        await run.WaitForRetryAsync();

        await run.CancelAsync();

        Assert.Equal(ActorStatus.Cancelled, (await run.WaitForEndAsync()).Status);
        Assert.False(await run.Receiver.TryWaitForAsync(calls => calls.Length > 1, TimeSpan.FromSeconds(4)));
    }

    [Theory]
    [InlineData(1, null, 5, null)] // The module leaves retries off, so the host cannot turn them on.
    [InlineData(3, null, null, 10)]
    [InlineData(3, null, 5, 10)]
    [InlineData(3, null, 1, null)]
    [InlineData(3, 1, 5, null)]
    [InlineData(3, 2, 5, 10)]
    public void The_host_changes_only_retries_that_the_module_allows(int declared, int? limit, int? job, int? expectedSeconds) =>
        Assert.Equal(expectedSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
            Retries(limit, new() { MaxAttempts = job }).DelayAfterFault(Activity(declared, firstDelaySeconds: 10), earlierFaults: 0));

    [Fact]
    public void The_delay_doubles_up_to_five_minutes()
    {
        var retries = Retries(limit: null, new());

        Assert.Equal([10, 20, 40, 80, 160, 300, 300], Delays(firstDelaySeconds: 10));
        Assert.Equal([600, 600, 600, 600, 600, 600, 600], Delays(firstDelaySeconds: 600));

        IEnumerable<double?> Delays(int firstDelaySeconds) => Enumerable.Range(0, 8)
            .Select(earlier => retries.DelayAfterFault(Activity(8, firstDelaySeconds), earlier)?.TotalSeconds).TakeWhile(delay => delay is not null);
    }

    [Fact]
    public void The_host_changes_the_first_delay() => Assert.Equal(TimeSpan.FromSeconds(2),
        Retries(limit: null, new() { FirstDelay = TimeSpan.FromSeconds(1) }).DelayAfterFault(Activity(3, firstDelaySeconds: 10), earlierFaults: 1));

    private static EngineJobs Retries(int? limit, JobSettings job) =>
        new(new(64, 2, limit, 10, new Dictionary<string, JobSettings> { [CallService.Type] = job }, [Elsa.Actors.Durable.JobPool.Default], new Dictionary<int, string>()), [], NullLogger<EngineJobs>.Instance);

    private static HostedActivityRef Activity(int maxAttempts, int firstDelaySeconds)
    {
        var services = new ServiceCollection().AddActivity<CallService>().BuildServiceProvider();
        var declared = services.GetRequiredService<IActivityRegistry>().All.Single().Descriptor;
        var background = declared.Background! with { MaxAttempts = maxAttempts, FirstRetryDelayMilliseconds = firstDelaySeconds * 1000 };
        return new(CallService.Type) { ActivationRegistration = new ActivityRegistration(declared with { Background = background }, (_, _) => throw new NotSupportedException()) };
    }
}
