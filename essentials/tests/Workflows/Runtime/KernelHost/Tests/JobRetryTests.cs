using System.Net;
using Elsa.Activities;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.KernelHosting;
using Kernel.Foundation.Contracts;
using Kernel.Native;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>A background activity that fails runs again when its module and the host allow it. The cluster tests cover a lost host.</summary>
public sealed class JobRetryTests
{
    [Fact]
    public async Task A_job_runs_again_with_the_same_effect_key_until_it_succeeds()
    {
        await using var run = await RetriedRun.StartAsync((_, earlier) => earlier < 2 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK);

        Assert.Equal(ActorStatus.Finished, (await run.WaitForEndAsync()).Status);

        var attempts = run.ServiceCalls;
        Assert.Equal(3, attempts.Length);
        Assert.Single(attempts.Select(call => call.EffectKey).Distinct());
        Assert.Single(run.Receiver.Calls, call => call.Branch == "downstream");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_job_that_a_module_registers_runs_again_with_the_same_effect_key(bool detached)
    {
        await using var run = await RetriedRun.StartAsync((_, earlier) => earlier < 2 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK,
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
        await using var run = await RetriedRun.StartAsync((_, _) => answer, activity: RequestServiceCall.Type);

        Assert.Equal(ActorStatus.Faulted, (await run.WaitForEndAsync()).Status);
        Assert.Equal(expectedCalls, run.ServiceCalls.Length);
    }

    [Fact]
    public async Task A_job_that_did_its_work_does_not_run_again_when_its_result_cannot_be_saved()
    {
        await using var run = await RetriedRun.StartAsync((_, _) => HttpStatusCode.PartialContent, activity: RequestServiceCall.Type);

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
        await using var run = await RetriedRun.StartAsync((_, _) => answer, jobAttempts);

        var ended = await run.WaitForEndAsync();

        Assert.Equal((ActorStatus.Faulted, "service." + answer), ended);
        Assert.Equal(expectedCalls, run.ServiceCalls.Length);
    }

    [Fact]
    public async Task A_cancelled_workflow_does_not_run_its_failed_job_again()
    {
        await using var run = await RetriedRun.StartAsync((_, _) => HttpStatusCode.ServiceUnavailable, retryDelay: TimeSpan.FromSeconds(2));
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

    private static KernelJobs Retries(int? limit, JobSettings job) =>
        new(new(64, 2, limit, new Dictionary<string, JobSettings> { [CallService.Type] = job }), [], NullLogger<KernelJobs>.Instance);

    private static HostedActivityRef Activity(int maxAttempts, int firstDelaySeconds)
    {
        var services = new ServiceCollection().AddActivity<CallService>().BuildServiceProvider();
        var declared = services.GetRequiredService<IActivityRegistry>().All.Single().Descriptor;
        var background = declared.Background! with { MaxAttempts = maxAttempts, FirstRetryDelayMilliseconds = firstDelaySeconds * 1000 };
        return new(CallService.Type) { ActivationRegistration = new ActivityRegistration(declared with { Background = background }, _ => throw new NotSupportedException()) };
    }

    /// <summary>One workflow that calls the service, on one SQLite host.</summary>
    private sealed class RetriedRun(DirectoryInfo directory, CancellationTokenSource deadline) : IAsyncDisposable
    {
        private Microsoft.AspNetCore.Builder.WebApplication? _app;
        private string _run = "";

        internal KernelWorkerClusterTests.HeldReceiver Receiver { get; private set; } = null!;
        internal KernelWorkerClusterTests.Call[] ServiceCalls => [.. Receiver.Calls.Where(call => call.Branch == "service")];
        private KernelShellRuntime Shell => _app!.Services.GetRequiredService<KernelShellRuntime>();

        internal static async Task<RetriedRun> StartAsync(Func<KernelWorkerClusterTests.Call, int, HttpStatusCode> answer, int? jobAttempts = null,
            TimeSpan? retryDelay = null, string activity = CallService.Type, bool detached = false)
        {
            var run = new RetriedRun(Directory.CreateTempSubdirectory("elsa-job-retry-"), new(TimeSpan.FromSeconds(60)));
            try
            {
                await run.StartHostAsync(answer, jobAttempts, retryDelay, activity, detached);
                return run;
            }
            catch
            {
                await run.DisposeAsync();
                throw;
            }
        }

        private async Task StartHostAsync(Func<KernelWorkerClusterTests.Call, int, HttpStatusCode> answer, int? jobAttempts, TimeSpan? retryDelay,
            string activity, bool detached)
        {
            var token = deadline.Token;
            var settings = new KernelWorkerClusterNode.Settings("host", $"Data Source={Path.Combine(directory.FullName, "runtime.db")};Pooling=False",
                Provider: "Sqlite", KernelDatabase: Path.Combine(directory.FullName, "kernel.db"), JobAttempts: jobAttempts, ServiceRetryDelay: retryDelay);
            Receiver = await KernelWorkerClusterTests.HeldReceiver.StartAsync(() => TimeSpan.Zero, token);
            Receiver.Answer = (call, earlier) => call.Branch == "service" ? answer(call, earlier) : HttpStatusCode.OK;
            Receiver.ReleaseAll();
            await KernelWorkerClusterNode.PublishAsync(settings,
                [KernelWorkerClusterNode.ServiceCall("jobs", Receiver.Address, PersistenceMode.Balanced, activity, detached)], token);
            _app = KernelWorkerClusterNode.Build(settings);
            await Shell.StartAsync(token);
            await _app.StartAsync(token);
            using var http = new HttpClient { BaseAddress = new(_app.Urls.Single()) };
            _run = (await KernelWorkerClusterNode.ExecuteAsync(http, "jobs", token)).WorkflowExecutionId!;
        }

        internal async Task<(ActorStatus Status, string? Fault)> WaitForEndAsync()
        {
            await using var scope = await _app!.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(KernelWorkerClusterNode.Scope);
            var runs = scope.ServiceProvider.GetRequiredService<KernelRuns>();
            while (true)
            {
                // The run has no row before its first turn.
                if ((await runs.GetAsync(new(_run), deadline.Token)).Run is { View.Header: { EndedAt: not null } header } run)
                    return (header.Status, run.Run.SubStatus);
                await Task.Delay(20, deadline.Token);
            }
        }

        /// <summary>Waits until the failed job waits for its next attempt.</summary>
        internal async Task WaitForRetryAsync()
        {
            await using var connection = new SqliteConnection($"Data Source={Path.Combine(directory.FullName, "kernel.db")};Pooling=False;Mode=ReadOnly");
            await connection.OpenAsync(deadline.Token);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT EXISTS (SELECT 1 FROM elsa_engine_worker_assignment WHERE FailedAttempts = 1 AND AvailableAt IS NOT NULL)";
            while (await command.ExecuteScalarAsync(deadline.Token) is not 1L) await Task.Delay(20, deadline.Token);
        }

        internal async Task CancelAsync()
        {
            using var http = new HttpClient { BaseAddress = new(_app!.Urls.Single()) };
            using var request = new HttpRequestMessage(HttpMethod.Post, $"/runtime/workflows/instances/{_run}/cancel");
            request.Headers.Add("X-Fixture-Subject", "accepted");
            request.Headers.Add("X-Fixture-Manage", "yes");
            using var response = await http.SendAsync(request, deadline.Token);
            Assert.True(response.IsSuccessStatusCode, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync(deadline.Token)}");
        }

        public async ValueTask DisposeAsync()
        {
            if (_app is not null)
            {
                await Shell.StopAsync(CancellationToken.None);
                await _app.DisposeAsync();
            }
            if (Receiver is not null) await Receiver.DisposeAsync();
            deadline.Dispose();
            directory.Delete(recursive: true);
        }
    }
}
