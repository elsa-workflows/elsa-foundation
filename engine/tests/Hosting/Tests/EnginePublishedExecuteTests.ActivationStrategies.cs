using System.Net;
using System.Net.Http.Json;
using Elsa.Workflows.Runtime.Api.Models;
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
    public async Task PostgreSql_two_nodes_that_start_one_singleton_at_once_get_one_run(bool atomicAdmission)
    {
        const int rounds = 10;
        const int callersPerNode = 8;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        // Without a strategy, the node that takes the request would run this workflow up to its wait before it is recorded.
        await using var first = await OneNodeHost.StartAsync("singleton_" + (atomicAdmission ? "atomic" : "leased"), atomicAdmission,
            [WithActivationStrategy(ExecutableOf("job", "job", Sequence("sequence", Node("wait", Types.Delay, [Literal("Duration", "01:00:00", "TimeSpan")]))), "Singleton")],
            token, owners: atomicAdmission ? 2 : 1);
        await using var second = await first.AddNodeAsync(token);

        for (var round = 0; round < rounds; round++)
        {
            var answers = await Task.WhenAll(Enumerable.Range(0, callersPerNode).SelectMany(_ => new[] { StartAsync(first), StartAsync(second) }));

            var run = Assert.Single(answers, answer => answer.Status == HttpStatusCode.OK).View.WorkflowExecutionId;
            Assert.All(answers.Where(answer => answer.Status != HttpStatusCode.OK), refused => Assert.Equal(
                (HttpStatusCode.Conflict, "AlreadyRunning", run), (refused.Status, refused.View.Reason, refused.View.ActiveWorkflowExecutionId)));
            while (await second.ReadRevisionAsync(run!, token) is null) await Task.Delay(5, token);
            await second.CancelAsync(run!, token);
            await first.WaitForEndAsync(run!, token);
        }

        async Task<(HttpStatusCode Status, WorkflowExecutionStartDispatchView View)> StartAsync(OneNodeHost node)
        {
            using var response = await node.SendAsync(HttpMethod.Post, node.ExecutePath, token);
            return (response.StatusCode, Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token)));
        }
    }
}
