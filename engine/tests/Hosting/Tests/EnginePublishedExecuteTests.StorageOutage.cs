using System.Net;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.TestSupport.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

public sealed partial class EnginePublishedExecuteTests
{
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task PostgreSql_node_answers_unavailable_while_its_database_restarts_and_serves_again_afterwards()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var host = await OneNodeHost.StartAsync("outage", atomicAdmission: true, [ExecutableOf("outage", "outage", Sequence("sequence"))], token);
        var run = await host.StartRunAsync(token);
        await host.WaitForEndAsync(run, token);
        var instance = "/runtime/workflows/instances/" + run;
        (HttpMethod Method, string Path)[] requests =
        [
            (HttpMethod.Get, "/runtime/workflows/instances/page"), (HttpMethod.Get, instance), (HttpMethod.Get, instance + "/activity-executions"),
            (HttpMethod.Get, instance + "/history"), (HttpMethod.Get, instance + "/recovery"), (HttpMethod.Get, "/runtime/workflows/retention"),
            (HttpMethod.Post, instance + "/cancel"),
            (HttpMethod.Delete, instance), (HttpMethod.Post, host.ExecutePath)
        ];

        await host.Database.CloseAsync(token);
        // The first round meets the connections that were cut, the second one the server that refuses new ones.
        for (var round = 0; round < 2; round++)
            foreach (var (method, path) in requests)
            {
                using var response = await host.SendAsync(method, path, token);
                Assert.Equal((path, HttpStatusCode.ServiceUnavailable), (path, response.StatusCode));
                Assert.Equal((path, method != HttpMethod.Post), (path, response.Headers.RetryAfter is not null));
            }

        await host.Database.OpenAsync(token);
        while (await StatusAsync(HttpMethod.Get, instance) != HttpStatusCode.OK) await Task.Delay(50, token);
        while (await StatusAsync(HttpMethod.Post, host.ExecutePath) != HttpStatusCode.OK) await Task.Delay(50, token);

        async Task<HttpStatusCode> StatusAsync(HttpMethod method, string path)
        {
            using var response = await host.SendAsync(method, path, token);
            return response.StatusCode;
        }
    }
}
