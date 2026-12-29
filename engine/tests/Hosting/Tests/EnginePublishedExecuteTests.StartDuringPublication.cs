using System.Net;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed partial class EnginePublishedExecuteTests
{
    // An atomic admission checks the publication in the commit of the start, the other one before it.
    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_workflow_starts_while_another_one_is_published(bool atomicAdmission)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        var policy = new InterruptingPolicy();
        await using var host = await OneNodeHost.StartAsync("start_publish_" + (atomicAdmission ? "atomic" : "leased"), atomicAdmission,
            [ExecutableOf("job", "job", Sequence("sequence", WriteLine("line", Literal("text", "job"))))], token,
            configureServices: services => services.Replace(ServiceDescriptor.Singleton<IWorkflowExecutableStartPolicy>(policy)));
        policy.Once = () => host.PublishAsync(
            ExecutableOf("other", "other", Sequence("sequence", WriteLine("line", Literal("text", "other")))), token);

        var run = await host.StartRunAsync(token);

        Assert.Null(policy.Once);
        await host.WaitForEndAsync(run, token);
    }

    // A start that saves its run does not depend on what it read first: the publication is checked again as the run is recorded.
    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_start_is_refused_when_another_node_unpublishes_the_workflow_before_its_run_is_recorded(bool atomicAdmission)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        var policy = new InterruptingPolicy();
        var job = ExecutableOf("job", "job", Sequence("sequence", WriteLine("line", Literal("text", "job"))));
        await using var first = await OneNodeHost.StartAsync("start_unpublish_" + (atomicAdmission ? "atomic" : "leased"), atomicAdmission,
            [job], token, configureServices: services => services.Replace(ServiceDescriptor.Singleton<IWorkflowExecutableStartPolicy>(policy)));
        await using var second = await first.AddNodeAsync(token);
        policy.Once = () => second.UnpublishAsync(job, token);

        using var response = await first.SendAsync(HttpMethod.Post, first.ExecutePath, token);

        Assert.Null(policy.Once);
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(token)}");
        Assert.False(await first.QueryAsync(engine => engine.Set<InstanceEntity>().AnyAsync(token)));
    }

    // A caller behind a load balancer can't choose the host that published it.
    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_workflow_starts_on_every_node_once_it_is_published(bool atomicAdmission)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var first = await OneNodeHost.StartAsync("publish_start_" + (atomicAdmission ? "atomic" : "leased"), atomicAdmission,
            [ExecutableOf("job", "job", Sequence("sequence", WriteLine("line", Literal("text", "job"))))], token);
        await using var second = await first.AddNodeAsync(token);
        await first.PublishAsync(ExecutableOf("other", "other", Sequence("sequence", WriteLine("line", Literal("text", "other")))), token);

        using var response = await second.SendAsync(HttpMethod.Post, "/runtime/workflows/executables/other/execute", token);

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(token)}");
    }

    /// <summary>Does <see cref="Once"/> when a start has read what it starts, and before it is admitted.</summary>
    private sealed class InterruptingPolicy : IWorkflowExecutableStartPolicy
    {
        public Func<Task>? Once { get; set; }

        public async ValueTask<WorkflowExecutableStartDecision> EvaluateAsync(WorkflowExecutableStartPolicyContext context, CancellationToken cancellationToken)
        {
            if (Once is { } work)
            {
                Once = null;
                await work();
            }

            return WorkflowExecutableStartDecision.Allow();
        }
    }
}
