using System.Collections.Concurrent;
using System.Diagnostics;
using System.Linq.Expressions;
using System.Net;
using System.Net.Http.Json;
using System.Runtime.InteropServices;
using System.Text.Json;
using Elsa.Integrations.Sdk.Delivery;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit;
using Xunit.Abstractions;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>Concurrent background jobs on several Elsa processes over one database (#6993).</summary>
public sealed class EngineWorkerClusterTests(ITestOutputHelper output)
{
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task A_free_host_runs_jobs_that_the_owner_has_no_capacity_for()
    {
        await using var cluster = await Cluster.CreateAsync(output, TimeSpan.FromSeconds(90), 8, PersistenceMode.Balanced, "a", "b");
        var one = await cluster.StartNodeAsync("one");
        for (var i = 0; i < 8; i++) await cluster.ExecuteAsync(one, i);
        await cluster.Receiver.WaitForAsync(calls => calls.Length == 2);
        // The second host has room for every waiting job. It owns a fifth of the partitions, so most of the jobs are not its own.
        await cluster.StartNodeAsync("two", hostCapacity: 16, owners: 1);
        await cluster.Receiver.TryWaitForAsync(calls => calls.Length == 16, TimeSpan.FromSeconds(15));
        await cluster.ReportAsync("both hosts up");
        Assert.Equal(16, cluster.Receiver.Calls.Length);
    }

    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(PersistenceMode.Ephemeral)]
    [InlineData(PersistenceMode.Balanced)]
    [InlineData(PersistenceMode.Durable)]
    public async Task A_surviving_host_finishes_the_jobs_of_a_killed_host(PersistenceMode mode)
    {
        await using var cluster = await Cluster.CreateAsync(output, TimeSpan.FromSeconds(90), 1, mode, "a", "b");
        var one = await cluster.StartNodeAsync("one");
        await cluster.ExecuteAsync(one, 0);
        await cluster.Receiver.WaitForAsync(calls => calls.Length == 2);
        await cluster.StartNodeAsync("two");
        one.Kill();
        cluster.Mark("host one killed");
        await cluster.Receiver.WaitForAsync(calls => calls.Count(call => call.Node == "two") == 2);
        await cluster.ReportAsync("both jobs entered again");
        cluster.Receiver.ReleaseAll();
        await cluster.WaitForFinishedAsync(1);
        await cluster.ReportAsync("finished");
        Assert.Equal(new[] { "a:one", "a:two", "b:one", "b:two", "downstream:two" },
            cluster.Receiver.Calls.Select(call => $"{call.Branch}:{call.Node}").Order(StringComparer.Ordinal));
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task A_running_host_finishes_work_in_a_new_class_when_its_only_owner_dies()
    {
        await using var cluster = await Cluster.CreateAsync(output, TimeSpan.FromSeconds(90), 1, PersistenceMode.Balanced, "a", "b");
        await cluster.StartNodeAsync("ordinary");

        // Only the ordinary host serves the default job pool. Hold both calls there while the batch host owns the workflow.
        var batch = await cluster.StartNodeAsync(new EngineWorkerClusterNode.Settings("batch", cluster.Database, Pools: ["other"], BatchWorkflow: "jobs-0"));
        await cluster.ExecuteAsync(batch, 0);
        await cluster.Receiver.WaitForAsync(calls => calls.Length >= 2);

        // Only the batch host has a worker for group 1. Check who owns the held jobs' partition before killing it.
        await using var engine = cluster.OpenEngine();
        var owner = await (from job in engine.WorkerAssignmentRows()
            join partition in engine.PartitionRows() on job.Partition equals partition.Id
            select partition.Owner).Distinct().SingleAsync(cluster.Token);
        Assert.EndsWith("-group-1", owner, StringComparison.Ordinal);

        batch.Kill();
        cluster.Receiver.ReleaseAll();
        await cluster.WaitForFinishedAsync(1);
        Assert.Equal(["a:ordinary", "b:ordinary", "downstream:ordinary"],
            cluster.Receiver.Calls.Select(call => $"{call.Branch}:{call.Node}").Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The first host owns the workflows and has no capacity left, so the second host runs their jobs. Losing the worker repeats
    /// its unfinished jobs. Losing the owner repeats none of them: an attempt outlives the owner of its workflow.
    /// </summary>
    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData("two")]
    [InlineData("one")]
    public async Task Jobs_on_another_host_survive_the_loss_of_either_host(string lost)
    {
        await using var cluster = await Cluster.CreateAsync(output, TimeSpan.FromSeconds(120), 6, PersistenceMode.Balanced, "a", "b");
        var one = await cluster.StartNodeAsync("one");
        for (var i = 0; i < 6; i++) await cluster.ExecuteAsync(one, i);
        await cluster.Receiver.WaitForAsync(calls => calls.Length == 2);
        var two = await cluster.StartNodeAsync("two", hostCapacity: 10, owners: 1);
        Assert.True(await cluster.Receiver.TryWaitForAsync(calls => calls.Length == 12, TimeSpan.FromSeconds(12)), "The free host left jobs waiting.");
        await using (var engine = cluster.OpenEngine())
        {
            var owners = await engine.PartitionRows()
                .Where(partition => engine.WorkerAssignmentRows().Any(job => job.Partition == partition.Id))
                .GroupBy(partition => partition.Owner).Select(owned => $"{owned.Key} {owned.Count()}").ToListAsync(cluster.Token);
            output.WriteLine("  workflow owners: " + string.Join(", ", owners));
        }
        var first = cluster.Receiver.Calls;
        (lost == "one" ? one : two).Kill();
        cluster.Mark($"host {lost} killed");
        var repeated = first.Where(call => call.Node == lost).Select(call => (call.Workflow, call.Branch)).ToHashSet();
        cluster.Receiver.Release(call => call.Node != lost);
        if (lost == "two") await cluster.Receiver.WaitForAsync(calls => calls.Count(call => call.Node == "one") > 2);
        cluster.Receiver.ReleaseAll();
        await cluster.WaitForFinishedAsync(6);
        await cluster.ReportAsync("finished");
        var calls = cluster.Receiver.Calls.GroupBy(call => (call.Workflow, call.Branch)).ToDictionary(group => group.Key, group => group.Count());
        Assert.Equal(18, calls.Count);
        Assert.All(calls, call => Assert.Equal(repeated.Contains(call.Key) ? 2 : 1, call.Value));
    }

    /// <summary>A host that is paused past its leases, and answers after another host took its workflow over.</summary>
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task A_late_result_from_a_paused_host_is_applied_once()
    {
        await using var cluster = await Cluster.CreateAsync(output, TimeSpan.FromSeconds(120), 1, PersistenceMode.Balanced, "a", "b");
        var one = await cluster.StartNodeAsync("one");
        await cluster.ExecuteAsync(one, 0);
        await cluster.Receiver.WaitForAsync(calls => calls.Length == 2);
        await cluster.StartNodeAsync("two");
        await cluster.PauseAsync(one);
        cluster.Mark("host one paused");
        await cluster.Receiver.WaitForAsync(calls => calls.Count(call => call.Node == "two") == 2);
        // Both of the first host's requests are answered while it is paused. It reads the answers when it resumes.
        cluster.Receiver.Release(call => call.Node == "one");
        one.Resume();
        cluster.Mark("host one resumed");
        await Task.Delay(TimeSpan.FromSeconds(3), cluster.Token);
        await cluster.ReportAsync("after the late results");
        Assert.DoesNotContain(cluster.Receiver.Calls, call => call.Branch == "downstream");
        cluster.Receiver.ReleaseAll();
        await cluster.WaitForFinishedAsync(1);
        await cluster.ReportAsync("finished");
        Assert.Single(cluster.Receiver.Calls, call => call.Branch == "downstream");
        Assert.Equal(5, cluster.Receiver.Calls.Length);
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task A_workflow_keeps_its_job_limit_across_hosts()
    {
        await using var cluster = await Cluster.CreateAsync(output, TimeSpan.FromSeconds(90), 1, PersistenceMode.Balanced, "a", "b", "c", "d");
        var one = await cluster.StartNodeAsync("one", hostCapacity: 4);
        await cluster.StartNodeAsync("two", hostCapacity: 4);
        await cluster.ExecuteAsync(one, 0);
        await cluster.Receiver.WaitForAsync(calls => calls.Length == 2);
        await Task.Delay(TimeSpan.FromSeconds(3), cluster.Token);
        await cluster.ReportAsync("limit reached");
        Assert.Equal(2, cluster.Receiver.Calls.Length);
        cluster.Receiver.Release(call => true, count: 1);
        await cluster.Receiver.WaitForAsync(calls => calls.Length == 3);
        cluster.Receiver.ReleaseAll();
        await cluster.WaitForFinishedAsync(1);
        Assert.Equal(5, cluster.Receiver.Calls.Length);
    }

    /// <summary>A Test Run keeps its jobs under a tenant of its own.</summary>
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task A_test_run_executes_its_background_jobs()
    {
        await using var cluster = await Cluster.CreateAsync(output, TimeSpan.FromSeconds(100), 1, PersistenceMode.Balanced, "a", "b");
        var one = await cluster.StartNodeAsync("one");
        cluster.Receiver.ReleaseAll();
        EngineWorkerClusterNode.TestRun run;
        do
        {
            using var response = await one.Http.PostAsync("/fixture/test-runs/jobs-0", null, cluster.Token);
            run = (await response.Content.ReadFromJsonAsync<EngineWorkerClusterNode.TestRun>(cluster.Token))!;
            cluster.Mark($"test run {run}");
            if (run.Status != "Accepted") await Task.Delay(200, cluster.Token);
        } while (run.Status != "Accepted");
        await cluster.Receiver.TryWaitForAsync(calls => calls.Length == 3, TimeSpan.FromSeconds(10));
        await using (var engine = cluster.OpenEngine())
            foreach (var job in await engine.WorkerAssignmentRows().ToListAsync(cluster.Token))
                output.WriteLine($"  assignment tenant {job.Tenant} key {job.JobKey} slot {job.Slot} attempt {job.AttemptNumber}");
        EngineWorkerClusterNode.TestRun state;
        do
        {
            await Task.Delay(200, cluster.Token);
            state = (await one.Http.GetFromJsonAsync<EngineWorkerClusterNode.TestRun>($"/fixture/test-runs/{run.Run}", cluster.Token))!;
        } while (state.Status == "Running");
        cluster.Mark($"ended {state}");
        await cluster.ReportAsync("ended");
        Assert.Equal(3, cluster.Receiver.Calls.Length);
        Assert.Equal("Finished", state.Status);
    }

    /// <summary>A host that stops lets its jobs finish. No other host runs them again.</summary>
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task A_stopping_host_finishes_its_jobs()
    {
        await using var cluster = await Cluster.CreateAsync(output, TimeSpan.FromSeconds(90), 1, PersistenceMode.Balanced, "a", "b");
        var one = await cluster.StartNodeAsync("one");
        await cluster.ExecuteAsync(one, 0);
        await cluster.Receiver.WaitForAsync(calls => calls.Length == 2);
        await cluster.StartNodeAsync("two");
        var stopping = one.StopAsync(cluster.Token);
        cluster.Mark("host one stopping");
        await Task.Delay(TimeSpan.FromSeconds(2), cluster.Token);
        Assert.False(stopping.IsCompleted);
        cluster.Receiver.ReleaseAll();
        await stopping;
        cluster.Mark("host one stopped");
        await cluster.WaitForFinishedAsync(1);
        await cluster.ReportAsync("finished");
        Assert.Equal(3, cluster.Receiver.Calls.Length);
    }

    /// <summary>A job that outlasts the stop goes to another host at once, not when its lease runs out.</summary>
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task A_stopping_host_gives_back_the_jobs_it_cannot_finish()
    {
        await using var cluster = await Cluster.CreateAsync(output, TimeSpan.FromSeconds(90), 1, PersistenceMode.Balanced, "a", "b");
        var one = await cluster.StartNodeAsync("one");
        await cluster.ExecuteAsync(one, 0);
        await cluster.Receiver.WaitForAsync(calls => calls.Length == 2);
        await cluster.StartNodeAsync("two");
        await one.StopAsync(cluster.Token);
        cluster.Mark("host one stopped");
        Assert.True(await cluster.Receiver.TryWaitForAsync(calls => calls.Count(call => call.Node == "two") == 2, TimeSpan.FromSeconds(5)),
            "The jobs waited for a lease of the stopped host.");
        cluster.Receiver.ReleaseAll();
        await cluster.WaitForFinishedAsync(1);
        await cluster.ReportAsync("finished");
        Assert.Equal(5, cluster.Receiver.Calls.Length);
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task A_dropped_connection_does_not_repeat_finished_jobs()
    {
        const int workflows = 6;
        await using var cluster = await Cluster.CreateAsync(output, TimeSpan.FromSeconds(90), workflows, PersistenceMode.Balanced, "a", "b");
        var one = await cluster.StartNodeAsync("one", hostCapacity: 2 * workflows);
        for (var i = 0; i < workflows; i++) await cluster.ExecuteAsync(one, i);
        await cluster.Receiver.WaitForAsync(calls => calls.Length == 2 * workflows);
        cluster.Receiver.ReleaseAll();
        // The host saves the results while its connections are cut.
        for (var cut = 0; cut < 10; cut++)
        {
            await cluster.CutConnectionsAsync();
            await Task.Delay(5, cluster.Token);
        }
        await cluster.WaitForFinishedAsync(workflows);
        await cluster.ReportAsync("finished");
        Assert.Equal(3 * workflows, cluster.Receiver.Calls.Length);
    }

    /// <summary>Workflows wait before they add jobs to a full queue. The wait outlives its host.</summary>
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task A_full_queue_slows_new_work()
    {
        const int first = 10, workflows = 40;
        await using var cluster = await Cluster.CreateAsync(output, TimeSpan.FromSeconds(90), workflows, PersistenceMode.Balanced, "a", "b");
        var one = await cluster.StartNodeAsync("one");
        var two = await cluster.StartNodeAsync("two");
        // With only one host running jobs, eight waiting jobs can already trigger the full queue warning.
        await cluster.ExecuteAsync(one, 0);
        await cluster.ExecuteAsync(two, 1);
        await cluster.Receiver.WaitForAsync(calls => calls.Length == 4);

        for (var i = 2; i < first; i++) await cluster.ExecuteAsync(i % 2 == 0 ? one : two, i);
        // Four jobs run and sixteen wait, four for each that runs.
        while (!new[] { one, two }.All(host => host.Log.Any(line => line.Contains("queue of worker pool default is full")))) await Task.Delay(50, cluster.Token);
        await cluster.ReportAsync("full");
        for (var i = first; i < workflows; i++) await cluster.ExecuteAsync(i % 2 == 0 ? one : two, i);
        await Task.Delay(TimeSpan.FromSeconds(3), cluster.Token);
        await cluster.ReportAsync("all started");
        Assert.Equal(2 * first, await cluster.CountJobsAsync(_ => true));
        one.Kill();
        cluster.Receiver.ReleaseAll();
        await cluster.WaitForFinishedAsync(workflows);
        await cluster.ReportAsync("finished");
        // The two jobs that ran on the killed host run again. No other job does.
        Assert.Equal(3 * workflows + 2, cluster.Receiver.Calls.Length);
    }

    /// <summary>The first host dies while a failed job waits for its next attempt. The other host goes on counting.</summary>
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task Another_host_retries_the_failed_job_of_a_killed_host()
    {
        await using var cluster = await Cluster.CreateAsync(output, TimeSpan.FromSeconds(90), 0, PersistenceMode.Balanced);
        await EngineWorkerClusterNode.PublishAsync(new("publisher", cluster.Database),
            [EngineWorkerClusterNode.ServiceCall("jobs-0", cluster.Receiver.Address, PersistenceMode.Balanced)], cluster.Token);
        cluster.Receiver.Answer = (_, _) => HttpStatusCode.ServiceUnavailable;
        cluster.Receiver.ReleaseAll();
        // Long enough to kill the first host before it starts the second attempt itself.
        var one = await cluster.StartNodeAsync("one", serviceRetryDelay: TimeSpan.FromSeconds(3));
        await cluster.ExecuteAsync(one, 0);
        while (await cluster.CountJobsAsync(job => job.FailedAttempts == 1 && job.AvailableAt != null) == 0) await Task.Delay(10, cluster.Token);
        one.Kill();
        cluster.Mark("host one killed");
        await cluster.StartNodeAsync("two");
        while (await cluster.CountJobsAsync(job => job.ReceiptUntil == null) > 0) await Task.Delay(50, cluster.Token);
        await cluster.ReportAsync("failed for good");
        Assert.Equal(["one", "two", "two"], cluster.Receiver.Calls.Select(call => call.Node));
        Assert.Single(cluster.Receiver.Calls.Select(call => call.EffectKey).Distinct());
        Assert.All(cluster.Receiver.Calls, call => Assert.Equal("0", call.LostAttempts));
    }

    /// <summary>Only the attempt after a lost host is told that an earlier one may have reached the service. Reported failures don't count.</summary>
    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(CallService.Type)]
    [InlineData(RequestServiceCall.Type)]
    public async Task A_job_learns_that_an_earlier_attempt_was_lost_with_its_host(string activity)
    {
        await using var cluster = await Cluster.CreateAsync(output, TimeSpan.FromSeconds(90), 1,
            (id, receiver) => EngineWorkerClusterNode.ServiceCall(id, receiver, PersistenceMode.Balanced, activity));
        cluster.Receiver.Answer = (call, earlier) => call.Branch == "service" && earlier == 0 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK;
        var one = await cluster.StartNodeAsync("one");
        await cluster.ExecuteAsync(one, 0);
        await cluster.Receiver.WaitForAsync(calls => calls.Length == 1);
        cluster.Receiver.Release(_ => true);
        await cluster.Receiver.WaitForAsync(calls => calls.Length == 2);
        await cluster.StartNodeAsync("two");
        one.Kill();
        cluster.Mark("host one killed during its second attempt");
        await cluster.Receiver.WaitForAsync(calls => calls.Length == 3);
        cluster.Receiver.ReleaseAll();
        await cluster.WaitForFinishedAsync(1);
        Assert.Equal(["one:0", "one:0", "two:1"],
            cluster.Receiver.Calls.Where(call => call.Branch == "service").Select(call => $"{call.Node}:{call.LostAttempts}"));
    }

    /// <summary>The host dies after the service got the message and before the host has its answer.</summary>
    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(UncertainDelivery.SendAgain, new[] { "one", "two" })]
    [InlineData(UncertainDelivery.ContinueAsUnknown, new[] { "one" })]
    public async Task The_author_decides_whether_a_message_is_sent_again_when_its_host_is_killed(UncertainDelivery ifUncertain, string[] senders)
    {
        await using var cluster = await Cluster.CreateAsync(output, TimeSpan.FromSeconds(90), 1,
            (id, receiver) => EngineWorkerClusterNode.Message(id, receiver, ifUncertain));
        var one = await cluster.StartNodeAsync("one");
        await cluster.ExecuteAsync(one, 0);
        await cluster.Receiver.WaitForAsync(calls => calls.Length == 1);
        await cluster.StartNodeAsync("two");
        one.Kill();
        cluster.Mark("host one killed while the service has its message");
        cluster.Receiver.ReleaseAll();
        await cluster.WaitForFinishedAsync(1);

        Assert.Equal(senders, cluster.Receiver.Calls.Where(call => call.Branch == "message").Select(call => call.Node));
        Assert.Equal("two", Assert.Single(cluster.Receiver.Calls, call => call.Branch == "downstream").Node);
    }

    internal sealed record Call(string Workflow, string Branch, string Node, TimeSpan At, string? EffectKey, string? LostAttempts);

    /// <summary>The service the jobs call. It holds every request until the test releases it.</summary>
    internal sealed class HeldReceiver : IAsyncDisposable
    {
        private readonly ConcurrentQueue<(Call Call, TaskCompletionSource Release)> _calls = new();
        private readonly WebApplication _app;
        private readonly CancellationToken _token;
        private volatile bool _open;

        private HeldReceiver(WebApplication app, CancellationToken token) => (_app, _token) = (app, token);
        internal string Address => _app.Urls.Single();
        internal Call[] Calls => [.. _calls.Select(item => item.Call)];

        /// <summary>The answer to a call that is released, by the number of earlier calls of its branch.</summary>
        internal Func<Call, int, HttpStatusCode> Answer { get; set; } = (_, _) => HttpStatusCode.OK;

        internal static async Task<HeldReceiver> StartAsync(Func<TimeSpan> clock, CancellationToken token)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(kestrel => kestrel.Listen(IPAddress.Loopback, 0));
            var app = builder.Build();
            var receiver = new HeldReceiver(app, token);
            app.MapGet("/job/{workflow}/{branch}", async (HttpContext context, string workflow, string branch) =>
            {
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var call = new Call(workflow, branch, context.Request.Headers[EngineWorkerClusterNode.NodeHeader].ToString(), clock(),
                    context.Request.Headers[CallService.EffectKeyHeader], context.Request.Headers[CallService.LostAttemptsHeader]);
                var earlier = receiver.Calls.Count(other => other.Workflow == workflow && other.Branch == branch);
                receiver._calls.Enqueue((call, release));
                if (receiver._open || branch == "downstream") release.TrySetResult();
                await release.Task.WaitAsync(token);
                return Results.StatusCode((int)receiver.Answer(call, earlier));
            });
            await app.StartAsync(token);
            return receiver;
        }

        internal void Release(Func<Call, bool> match, int count = int.MaxValue)
        {
            foreach (var (_, release) in _calls.Where(item => !item.Release.Task.IsCompleted && match(item.Call)).Take(count)) release.TrySetResult();
        }

        internal void ReleaseAll()
        {
            _open = true;
            Release(_ => true);
        }

        internal async Task WaitForAsync(Func<Call[], bool> done)
        {
            while (!done(Calls)) await Task.Delay(20, _token);
        }

        internal async Task<bool> TryWaitForAsync(Func<Call[], bool> done, TimeSpan limit)
        {
            var started = Stopwatch.GetTimestamp();
            while (!done(Calls))
            {
                if (Stopwatch.GetElapsedTime(started) > limit) return false;
                await Task.Delay(20, _token);
            }
            return true;
        }

        public async ValueTask DisposeAsync()
        {
            ReleaseAll();
            await _app.DisposeAsync();
        }
    }

    internal sealed class HostProcess(Process process, string name, ConcurrentQueue<string> log) : IDisposable
    {
        private const int MacSigStop = 17;
        private const int MacSigCont = 19;

        internal string Name => name;
        internal int ProcessId => process.Id;
        internal HttpClient Http { get; } = new();
        internal string[] Log => [.. log];

        internal static async Task<HostProcess> StartAsync(EngineWorkerClusterNode.Settings settings, Func<TimeSpan> clock, CancellationToken token)
        {
            var start = new ProcessStartInfo("dotnet") { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { typeof(EngineWorkerClusterNode).Assembly.Location, EngineWorkerClusterNode.Command, JsonSerializer.Serialize(settings) })
                start.ArgumentList.Add(argument);
            var process = Process.Start(start)!;
            var log = new ConcurrentQueue<string>();
            var ready = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            process.EnableRaisingEvents = true;
            process.Exited += (_, _) => ready.TrySetException(new InvalidOperationException($"Host '{settings.Name}' ended: {string.Join('\n', log)}"));
            process.OutputDataReceived += (_, line) => Read(line.Data);
            process.ErrorDataReceived += (_, line) => Read(line.Data);
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            var host = new HostProcess(process, settings.Name, log);
            try { host.Http.BaseAddress = new(await ready.Task.WaitAsync(token)); }
            catch { host.Dispose(); throw; }
            return host;

            void Read(string? line)
            {
                if (line is null) return;
                log.Enqueue($"{clock().TotalSeconds,7:0.000} {settings.Name}: {line}");
                if (line.StartsWith("ready ", StringComparison.Ordinal)) ready.TrySetResult(line["ready ".Length..]);
            }
        }

        internal void Kill()
        {
            process.Kill();
            process.WaitForExit();
        }

        internal void Pause() => Signal("STOP", MacSigStop);
        internal void Resume() => Signal("CONT", MacSigCont);

        internal async Task StopAsync(CancellationToken token)
        {
            await process.StandardInput.WriteLineAsync("stop".AsMemory(), token);
            await process.WaitForExitAsync(token);
        }

        private void Signal(string signal, int macSignal)
        {
            // On macOS, waiting for the kill command can block until the stopped host resumes.
            if (OperatingSystem.IsMacOS())
            {
                if (SendMacSignal(process.Id, macSignal) != 0)
                    Assert.Fail($"Could not send SIG{signal} to {name} (errno {Marshal.GetLastPInvokeError()}).");
                return;
            }

            using var kill = Process.Start("kill", [$"-{signal}", process.Id.ToString()]);
            kill.WaitForExit();
            Assert.Equal(0, kill.ExitCode);
        }

        [DllImport("libc", EntryPoint = "kill", SetLastError = true)]
        private static extern int SendMacSignal(int processId, int signal);

        public void Dispose()
        {
            Http.Dispose();
            if (!process.HasExited) Kill();
            process.Dispose();
        }
    }

    internal sealed class Cluster : IAsyncDisposable
    {
        private readonly ITestOutputHelper _output;
        private readonly ServerTestDatabase _database;
        private readonly CancellationTokenSource _deadline;
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly List<HostProcess> _hosts = [];
        internal HeldReceiver Receiver { get; private set; } = null!;
        internal CancellationToken Token => _deadline.Token;
        internal string Database => _database.ConnectionString;

        private Cluster(ITestOutputHelper output, ServerTestDatabase database, TimeSpan limit) =>
            (_output, _database, _deadline) = (output, database, new(limit));

        internal static Task<Cluster> CreateAsync(ITestOutputHelper output, TimeSpan limit, int workflows, PersistenceMode mode, params string[] branches) =>
            CreateAsync(output, limit, workflows, (id, receiver) => EngineWorkerClusterNode.ParallelJobs(id, receiver, mode, branches));

        internal static async Task<Cluster> CreateAsync(ITestOutputHelper output, TimeSpan limit, int workflows, Func<string, string, WorkflowExecutable> build)
        {
            ServerTestDatabase.RequireServer();
            var database = await ServerTestDatabase.CreateAsync("worker_cluster", CancellationToken.None);
            var cluster = new Cluster(output, database, limit);
            try
            {
                cluster.Receiver = await HeldReceiver.StartAsync(() => cluster._clock.Elapsed, cluster.Token);
                await EngineWorkerClusterNode.PublishAsync(new("publisher", cluster.Database), Enumerable.Range(0, workflows)
                    .Select(i => build("jobs-" + i, cluster.Receiver.Address)), cluster.Token);
                return cluster;
            }
            catch
            {
                await cluster.DisposeAsync();
                throw;
            }
        }

        internal void Mark(string text) => _output.WriteLine($"{_clock.Elapsed.TotalSeconds,7:0.000} {text}");

        internal Task<HostProcess> StartNodeAsync(string name, int hostCapacity = 2, int? owners = null, TimeSpan? serviceRetryDelay = null) =>
            StartNodeAsync(new(name, Database, hostCapacity, owners, ServiceRetryDelay: serviceRetryDelay));

        internal async Task<HostProcess> StartNodeAsync(EngineWorkerClusterNode.Settings settings)
        {
            var name = settings.Name;
            settings = settings with { Database = ServerTestDatabase.NameConnections(settings.Database, name) };
            var host = await HostProcess.StartAsync(settings, () => _clock.Elapsed, Token);
            _hosts.Add(host);
            Mark($"host {name} ready");
            return host;
        }

        /// <summary>Pauses a host between two transactions. One that is paused inside a transaction keeps its row locks, and no other host can take those jobs.</summary>
        internal async Task PauseAsync(HostProcess host)
        {
            host.Pause();
            while (await _database.HasOpenTransactionAsync(host.Name, host.ProcessId, Token))
            {
                host.Resume();
                await Task.Delay(20, Token);
                host.Pause();
            }
        }

        internal Task ExecuteAsync(HostProcess host, int workflow) => EngineWorkerClusterNode.ExecuteAsync(host.Http, "jobs-" + workflow, Token);

        internal async Task<int> CountJobsAsync(Expression<Func<ActorTables.WorkerAssignmentRow, bool>> jobs)
        {
            await using var engine = OpenEngine();
            return await engine.WorkerAssignmentRows().CountAsync(jobs, Token);
        }

        internal async Task WaitForFinishedAsync(int workflows)
        {
            // The root row stays until retention removes it.
            await using var engine = OpenEngine();
            while (await engine.ActorListItemRows().CountAsync(run => run.Status == (int)Elsa.Actors.Core.ActorStatus.Finished, Token) < workflows)
                await Task.Delay(50, Token);
        }

        internal EngineDbContext OpenEngine() => ServerTestDatabase.OpenEngine(Database);

        internal Task CutConnectionsAsync() => _database.CutConnectionsAsync(Token);

        internal async Task ReportAsync(string title)
        {
            Mark("--- " + title);
            foreach (var call in Receiver.Calls) _output.WriteLine($"  call {call.At.TotalSeconds,7:0.000} {call.Workflow}/{call.Branch} from {call.Node}");
            await using var engine = OpenEngine();
            foreach (var job in await engine.WorkerAssignmentRows().AsNoTracking().OrderBy(job => job.Slot == null).ThenBy(job => job.Slot).ThenBy(job => job.Partition).Take(24).ToListAsync(Token))
                _output.WriteLine($"  job partition {job.Partition} actor {job.Actor} key {job.JobKey} slot {job.Slot} worker {job.Worker} attempt {job.AttemptNumber} " +
                    $"entered {job.EnteredAt != null} staged {job.PendingResult != null} accepted {job.ReceiptUntil != null}");
            foreach (var owner in await engine.PartitionRows().GroupBy(partition => partition.Owner)
                .Select(owned => new { owned.Key, Count = owned.Count(), Epoch = owned.Max(partition => partition.Epoch) }).ToListAsync(Token))
                _output.WriteLine($"  owner {owner.Key} holds {owner.Count} partitions, highest epoch {owner.Epoch}");
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var host in _hosts)
            {
                host.Dispose();
                foreach (var line in host.Log.TakeLast(30)) _output.WriteLine(line);
            }
            if (Receiver is not null) await Receiver.DisposeAsync();
            await _database.DisposeAsync();
            _deadline.Dispose();
        }
    }
}
