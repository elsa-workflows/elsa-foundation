using System.Diagnostics;
using System.Net;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

// The limit on what one tenant starts per second (#7441). Every host runs four owners, each a node of the cluster.
public sealed partial class EnginePublishedExecuteTests
{
    private const int StartsPerSecond = 5;

    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Every_host_admits_its_full_start_rate_for_a_tenant(int hosts)
    {
        ServerTestDatabase.RequireServer();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token = deadline.Token;
        // An activity that reaches others keeps the first start on durable admission. The second one runs its first turn on a local owner.
        var durable = ExecutableOf("limit-durable", "limit-durable", Sequence("sequence",
            Node("one", Types.PublishEvent, [Literal("EventName", "nobody-listens", "String")])));
        var immediate = ExecutableOf("limit-immediate", "limit-immediate", Sequence("sequence", WriteLine("one", Literal("text", "one"))));
        await using var first = await OneNodeHost.StartAsync("start_limit", atomicAdmission: true, [durable, immediate], token, owners: 4,
            configureHosting: hosting => hosting.TenantRequestsPerSecond = StartsPerSecond);
        await using var second = hosts == 2 ? await first.AddNodeAsync(token) : null;
        OneNodeHost[] all = second is null ? [first] : [first, second];
        await WaitUntilTheClusterHasSettledAsync(first, hosts * 4, token);

        // Whatever the owners and hosts are, a second is enough for each host to admit its full rate again.
        await Task.WhenAll(all.Select(host => StartUntilRefusedAsync(host, durable)));
        await Task.Delay(TimeSpan.FromSeconds(1.1), token);
        foreach (var host in all)
            Assert.InRange((await StartUntilRefusedAsync(host, durable)).Accepted, StartsPerSecond, int.MaxValue);

        // The owners add nothing of their own: starts that they run themselves come out of the same limit.
        await Task.Delay(TimeSpan.FromSeconds(1.1), token);
        foreach (var host in all)
        {
            var (accepted, ranOnOwner, elapsed) = await StartUntilRefusedAsync(host, immediate);
            Assert.NotEqual(0, ranOnOwner);
            Assert.InRange(accepted, StartsPerSecond, StartsPerSecond * (1 + elapsed.TotalSeconds));
        }

        async Task<(int Accepted, int RanOnOwner, TimeSpan Elapsed)> StartUntilRefusedAsync(OneNodeHost host, Elsa.Workflows.Runtime.Core.Models.WorkflowExecutable executable)
        {
            var clock = Stopwatch.StartNew();
            for (int accepted = 0, ranOnOwner = 0; ;)
            {
                // Several at once, so that a slow machine still sends faster than the limit allows.
                var answers = await Task.WhenAll(Enumerable.Range(0, 8).Select(async _ =>
                {
                    using var response = await host.SendAsync(HttpMethod.Post,
                        $"/runtime/workflows/executables/{executable.Identity.ArtifactId}/execute", token);
                    return (response.StatusCode, Body: await response.Content.ReadAsStringAsync(token));
                }));
                Assert.All(answers, answer => Assert.True(answer.StatusCode is HttpStatusCode.OK or HttpStatusCode.TooManyRequests, $"{answer}"));
                accepted += answers.Count(answer => answer.StatusCode == HttpStatusCode.OK);
                ranOnOwner += answers.Count(answer => answer.Body.Contains("\"persistenceOutcome\":\"Committed\"", StringComparison.Ordinal));
                if (answers.Any(answer => answer.StatusCode == HttpStatusCode.TooManyRequests)) return (accepted, ranOnOwner, clock.Elapsed);
            }
        }
    }

    // A node reads the cluster's membership with its heartbeat, so all of them know every node once each has beaten after the
    // last one joined. While partitions still move, a first turn can lose its owner, and an owner without one takes no start.
    private static async Task WaitUntilTheClusterHasSettledAsync(OneNodeHost host, int nodes, CancellationToken token)
    {
        while (await host.QueryAsync(engine => engine.NodeRows().CountAsync(token)) != nodes) await Task.Delay(50, token);
        var joined = await host.QueryAsync(engine => engine.NodeRows().MaxAsync(node => node.SeenAt, token));
        while (!await host.QueryAsync(HasSettledAsync)) await Task.Delay(50, token);

        async Task<bool> HasSettledAsync(EngineDbContext engine)
        {
            var held = await engine.PartitionRows().Where(partition => partition.Owner != null).GroupBy(partition => partition.Owner)
                .Select(owned => owned.Count()).ToListAsync(token);
            return held.Count == nodes && held.Max() <= Math.Ceiling((double)held.Sum() / nodes) &&
                await engine.NodeRows().AllAsync(node => node.SeenAt > joined, token);
        }
    }
}
