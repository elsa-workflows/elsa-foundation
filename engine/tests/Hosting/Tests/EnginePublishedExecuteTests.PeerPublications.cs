using System.Net;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

/// <summary>Hosts on one database: what one host publishes, the others serve without a restart.</summary>
public sealed partial class EnginePublishedExecuteTests
{
    /// <summary>
    /// The second host is running before the workflow is published. Whether the hosts run schedules is a choice of their features
    /// (the Core image has none), and says nothing about what a peer publishes.
    /// </summary>
    [Trait("Database", "Server")]
    [SkippableTheory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_host_follows_what_another_host_publishes_replaces_and_unpublishes(bool runsSchedules)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        var token = deadline.Token;
        // The hosts of one database all run schedules or none does: the store refuses a host that differs.
        await using var publisher = await OneNodeHost.StartAsync("peer_publications", atomicAdmission: true, [Message("job", "job", "job")], token,
            configureServices: runsSchedules ? null : WithoutSchedules);
        await using var peer = await publisher.AddNodeAsync(token);
        var served = peer.Services.GetRequiredService<EngineServing>();
        Assert.Equal(runsSchedules, served.Capabilities.Schedules);
        var first = Message("peers@1", "peers", "first");
        var second = Message("peers@2", "peers", "second");

        var published = await publisher.PublishAsync(first, token);
        Assert.Equal(HttpStatusCode.OK, await StartOnPeerAsync(first));
        Assert.Equal("peers@1", ServedByPeer());

        var replaced = await publisher.PublishAsync(second, token, replaces: published);
        Assert.Equal(HttpStatusCode.OK, await StartOnPeerAsync(second));
        Assert.Equal("peers@2", ServedByPeer());
        Assert.Equal(HttpStatusCode.Conflict, await StartOnPeerAsync(first));

        await publisher.UnpublishAsync(second, token, replaced);
        Assert.Equal(HttpStatusCode.Conflict, await StartOnPeerAsync(second));
        // The peer hears of an unpublication only from its refresh, which runs every two seconds.
        var waited = System.Diagnostics.Stopwatch.GetTimestamp();
        while (ServedByPeer() is not null && System.Diagnostics.Stopwatch.GetElapsedTime(waited) < TimeSpan.FromSeconds(20))
            await Task.Delay(200, token);
        Assert.Null(ServedByPeer());

        async Task<HttpStatusCode> StartOnPeerAsync(WorkflowExecutable executable)
        {
            using var response = await peer.SendAsync(HttpMethod.Post, $"/runtime/workflows/executables/{executable.Identity.ArtifactId}/execute", token);
            return response.StatusCode;
        }

        string? ServedByPeer() => served.Slots.SingleOrDefault(slot => slot.DefinitionId == "peers")?.Workflow.Id;

        // Takes away what the Scheduling feature of the test host adds for a host to run schedules.
        static void WithoutSchedules(IServiceCollection services)
        {
            services.RemoveAll<EngineWorkflowScheduleActivities>();
            services.RemoveAllKeyed<Elsa.Activities.ITriggerIndex>(Elsa.Activities.TriggerReach.Recurrence);
        }

        static WorkflowExecutable Message(string artifactId, string definitionId, string message) => ExecutableOf(artifactId, definitionId,
            Sequence("sequence", SetOutput("output", "message", Literal("value", message))));
    }
}
