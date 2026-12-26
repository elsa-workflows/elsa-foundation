using System.Net;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed partial class EnginePublishedExecuteTests
{
    // One database admits a start in the commit of its publication, two databases in a transaction of the engine's own.
    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_workflow_starts_while_another_one_is_published(bool atomicAdmission)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        var policy = new PublishingPolicy();
        await using var host = await OneNodeHost.StartAsync("start_publish_" + (atomicAdmission ? "atomic" : "leased"), atomicAdmission,
            [ExecutableOf("job", "job", Sequence("sequence", WriteLine("line", Literal("text", "job"))))], token,
            configureServices: services => services.Replace(ServiceDescriptor.Singleton<IWorkflowExecutableStartPolicy>(policy)));
        policy.PublishAsync = () => host.PublishAsync(
            ExecutableOf("other", "other", Sequence("sequence", WriteLine("line", Literal("text", "other")))), token);

        var run = await host.StartRunAsync(token);

        Assert.Null(policy.PublishAsync);
        await host.WaitForEndAsync(run, token);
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

    /// <summary>Publishes a workflow once a start has read what it starts, and before it is admitted.</summary>
    private sealed class PublishingPolicy : IWorkflowExecutableStartPolicy
    {
        public Func<Task>? PublishAsync { get; set; }

        public async ValueTask<WorkflowExecutableStartDecision> EvaluateAsync(WorkflowExecutableStartPolicyContext context, CancellationToken cancellationToken)
        {
            if (PublishAsync is { } publish)
            {
                PublishAsync = null;
                await publish();
            }

            return WorkflowExecutableStartDecision.Allow();
        }
    }
}
