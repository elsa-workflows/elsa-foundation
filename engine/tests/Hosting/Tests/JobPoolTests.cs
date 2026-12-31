using System.Net;
using Elsa.Workflows.Runtime.Core.Models;
using Xunit;
using Xunit.Abstractions;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>Host processes in different worker pools, over one PostgreSQL database. The calls of the service belong to the pool "mail".</summary>
public sealed class JobPoolTests(ITestOutputHelper output)
{
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task Hosts_with_free_workers_run_only_the_jobs_of_their_own_pools()
    {
        await using var cluster = await CreateAsync(workflows: 4, services: ["service"], others: ["web"]);
        var web = await StartAsync(cluster, "web", pools: null);
        await StartAsync(cluster, "mail", "Mail");
        await StartAsync(cluster, "reports", "reports");
        for (var workflow = 0; workflow < 4; workflow++) await cluster.ExecuteAsync(web, workflow);

        await cluster.Receiver.WaitForAsync(calls => calls.Length == 8);
        cluster.Receiver.ReleaseAll();
        await cluster.WaitForFinishedAsync(4);

        Assert.Equal(["downstream:web", "service:mail", "web:web"],
            cluster.Receiver.Calls.Select(call => $"{call.Branch}:{call.Node}").Distinct().Order(StringComparer.Ordinal));
    }

    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(CallService.Type, false)]
    [InlineData(RequestServiceCall.Type, false)]
    [InlineData(RequestServiceCall.Type, true)]
    public async Task Every_attempt_of_every_kind_of_job_runs_in_its_pool(string activity, bool detached)
    {
        await using var cluster = await EngineWorkerClusterTests.Cluster.CreateAsync(output, TimeSpan.FromSeconds(60), workflows: 3,
            (id, receiver) => EngineWorkerClusterNode.ServiceCall(id, receiver, PersistenceMode.Balanced, activity, detached));
        cluster.Receiver.Answer = (call, earlier) => call.Branch == "service" && earlier == 0 ? HttpStatusCode.ServiceUnavailable : HttpStatusCode.OK;
        cluster.Receiver.ReleaseAll();
        var web = await StartAsync(cluster, "web", pools: null);
        await StartAsync(cluster, "mail", "mail");
        for (var workflow = 0; workflow < 3; workflow++) await cluster.ExecuteAsync(web, workflow);

        await cluster.Receiver.WaitForAsync(calls => calls.Count(call => call.Branch == "service") == 6);
        Assert.All(cluster.Receiver.Calls.Where(call => call.Branch == "service"), call => Assert.Equal("mail", call.Node));
        await cluster.WaitForFinishedAsync(3);
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task Jobs_wait_for_their_pool_while_the_workflow_uses_its_slots_elsewhere()
    {
        await using var cluster = await CreateAsync(workflows: 1, services: ["service"], others: ["a", "b"]);
        var web = await StartAsync(cluster, "web", pools: null);
        await cluster.ExecuteAsync(web, 0);

        await cluster.Receiver.WaitForAsync(calls => calls.Length == 2);
        cluster.Receiver.ReleaseAll();
        await Task.Delay(TimeSpan.FromSeconds(3), cluster.Token);
        Assert.Equal(["a", "b"], cluster.Receiver.Calls.Select(call => call.Branch).Order());

        await StartAsync(cluster, "mail", "mail");
        await cluster.WaitForFinishedAsync(1);
        Assert.Equal("mail", Assert.Single(cluster.Receiver.Calls, call => call.Branch == "service").Node);
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task The_jobs_of_a_killed_host_stay_in_their_pool()
    {
        await using var cluster = await CreateAsync(workflows: 1, services: ["service"], others: []);
        var web = await StartAsync(cluster, "web", pools: null);
        var mail = await StartAsync(cluster, "mail", "mail");
        await cluster.ExecuteAsync(web, 0);
        await cluster.Receiver.WaitForAsync(calls => calls.Length == 1);

        mail.Kill();
        while (await cluster.CountJobsAsync(job => job.Slot == null && job.ReceiptUntil == null && job.Pool == "mail") == 0) await Task.Delay(100, cluster.Token);
        await Task.Delay(TimeSpan.FromSeconds(3), cluster.Token);
        Assert.Single(cluster.Receiver.Calls);

        await StartAsync(cluster, "mail-2", "mail");
        cluster.Receiver.ReleaseAll();
        await cluster.WaitForFinishedAsync(1);
        Assert.Equal(["mail", "mail-2"], cluster.Receiver.Calls.Where(call => call.Branch == "service").Select(call => call.Node));
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task A_workflow_keeps_its_job_limit_across_pools()
    {
        await using var cluster = await CreateAsync(workflows: 1, services: ["service-1", "service-2"], others: ["a", "b"]);
        var web = await StartAsync(cluster, "web", pools: null);
        await StartAsync(cluster, "mail", "mail");
        await cluster.ExecuteAsync(web, 0);
        for (var ended = 0; ended < 3; ended++)
        {
            await cluster.Receiver.WaitForAsync(calls => calls.Length == ended + 2);
            await Task.Delay(TimeSpan.FromSeconds(2), cluster.Token);
            Assert.Equal(ended + 2, cluster.Receiver.Calls.Length);
            if (ended < 2) cluster.Receiver.Release(_ => true, count: 1);
        }
        cluster.Receiver.ReleaseAll();
        await cluster.WaitForFinishedAsync(1);
        Assert.Equal(5, cluster.Receiver.Calls.Length);
    }

    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(CallService.Type, false, null, "batch")]
    [InlineData(CallService.Type, false, "mail", "web")]
    [InlineData(RequestServiceCall.Type, false, null, "batch")]
    [InlineData(RequestServiceCall.Type, true, null, "batch")]
    public async Task Every_kind_of_job_without_a_pool_runs_in_the_pool_of_its_workload_class(string activity, bool detached, string? pool, string runsOn)
    {
        await using var cluster = await EngineWorkerClusterTests.Cluster.CreateAsync(output, TimeSpan.FromSeconds(60), workflows: 2,
            (id, receiver) => EngineWorkerClusterNode.ServiceCall(id, receiver, PersistenceMode.Balanced, activity, detached));
        cluster.Receiver.ReleaseAll();
        var web = await StartAsync("web", "default", "mail");
        await StartAsync("batch", "batch");
        for (var workflow = 0; workflow < 2; workflow++) await cluster.ExecuteAsync(web, workflow);

        await cluster.Receiver.WaitForAsync(calls => calls.Length == 4);
        await cluster.WaitForFinishedAsync(2);
        Assert.Equal(["jobs-0/downstream:web", "jobs-0/service:web", "jobs-1/downstream:batch", $"jobs-1/service:{runsOn}"],
            cluster.Receiver.Calls.Select(call => $"{call.Workflow}/{call.Branch}:{call.Node}").Order(StringComparer.Ordinal));

        Task<EngineWorkerClusterTests.HostProcess> StartAsync(string name, params string[] pools) => cluster.StartNodeAsync(
            new(name, cluster.Database, HostCapacity: 8, Pools: pools, ServicePool: pool, ClassPool: "Batch", BatchWorkflow: "jobs-1"));
    }

    private Task<EngineWorkerClusterTests.Cluster> CreateAsync(int workflows, string[] services, string[] others) => EngineWorkerClusterTests.Cluster.CreateAsync(output, TimeSpan.FromSeconds(90), workflows,
        (id, receiver) => EngineWorkerClusterNode.ParallelPools(id, receiver, services, others));

    private static Task<EngineWorkerClusterTests.HostProcess> StartAsync(EngineWorkerClusterTests.Cluster cluster, string name, params string[]? pools) =>
        cluster.StartNodeAsync(new(name, cluster.Database, HostCapacity: 8, Pools: pools, ServicePool: "mail"));
}
