using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using Elsa.Persistence.Core.Extensions;
using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Runtime.Api.Models;
using Elsa.Workflows.Runtime.Core.Contracts;
using Elsa.Workflows.Runtime.Core.Models;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Xunit;
using static Elsa.Workflows.Engine.Hosting.Testing.Compiled;

namespace Elsa.Workflows.Engine.Hosting.Tests;

// An Ephemeral run that ends at once writes nothing, so its start has no commit that could check the publication:
// what the start reads is all that stands between an unpublished workflow and a run.
public sealed partial class EnginePublishedExecuteTests
{
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task An_Ephemeral_start_reads_its_publication_once()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        var reads = new PublicationReads();
        await using var host = await OneNodeHost.StartAsync("ephemeral_reads", atomicAdmission: true, [EphemeralJob], token,
            configureServices: services => EngineRuntimeFixture.Intercept(services, reads));
        await host.ExecuteAsync(token);

        reads.Clear();
        var receipt = await host.ExecuteAsync(token);

        Assert.Equal("Volatile", receipt.PersistenceOutcome);
        Assert.Equal((1, 1), (reads.Sources, reads.Slots));
    }

    // The read is of the database, not of what this node learned from it a moment ago.
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task An_Ephemeral_start_is_refused_as_soon_as_another_node_has_unpublished_its_workflow()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        await using var first = await OneNodeHost.StartAsync("ephemeral_peer", atomicAdmission: true, [EphemeralJob], token);
        await using var second = await first.AddNodeAsync(token);
        await first.ExecuteAsync(token);

        await second.UnpublishAsync(EphemeralJob, token);
        using var response = await first.SendAsync(HttpMethod.Post, first.ExecutePath, token);

        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(token)}");
    }

    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task An_Ephemeral_start_is_refused_when_its_node_unpublishes_the_workflow_before_the_run_begins()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        var policy = new InterruptingPolicy();
        await using var host = await OneNodeHost.StartAsync("ephemeral_unpublish", atomicAdmission: true, [EphemeralJob], token,
            configureServices: services => services.Replace(ServiceDescriptor.Singleton<IWorkflowExecutableStartPolicy>(policy)));
        policy.Once = () => host.UnpublishAsync(EphemeralJob, token);

        using var response = await host.SendAsync(HttpMethod.Post, host.ExecutePath, token);

        Assert.Null(policy.Once);
        Assert.True(response.StatusCode == HttpStatusCode.Conflict, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(token)}");
    }

    // A start that read the publication before another node withdrew it counts as having arrived before the unpublish.
    // Its run needs nothing from the store, so it ends although its version is gone by then.
    [Trait("Database", "Server")]
    [SkippableFact]
    public async Task An_Ephemeral_run_ends_although_another_node_unpublished_and_removed_its_workflow_as_it_started()
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = deadline.Token;
        var policy = new InterruptingPolicy();
        await using var first = await OneNodeHost.StartAsync("ephemeral_removed", atomicAdmission: true, [EphemeralJob], token,
            configureServices: services => services.Replace(ServiceDescriptor.Singleton<IWorkflowExecutableStartPolicy>(policy)));
        await using var second = await first.AddNodeAsync(token);
        policy.Once = async () =>
        {
            await second.UnpublishAsync(EphemeralJob, token);
            await using var scope = await second.Services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScopeAsync(Scope);
            Assert.True(await scope.ServiceProvider.GetRequiredService<IWorkflowExecutableStore>().DeleteAsync(EphemeralJob.Identity.ArtifactId, token));
        };

        using var response = await first.SendAsync(HttpMethod.Post, first.ExecutePath, token);

        Assert.Null(policy.Once);
        // The first node asks every two seconds what its peers published. A start that meets that moment is refused instead,
        // because the node no longer serves the workflow.
        if (response.StatusCode == HttpStatusCode.Conflict)
        {
            Assert.Empty(first.Services.GetRequiredService<EngineServing>().Slots);
            return;
        }
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode} {await response.Content.ReadAsStringAsync(token)}");
        var receipt = Assert.IsType<WorkflowExecutionStartDispatchView>(await response.Content.ReadFromJsonAsync<WorkflowExecutionStartDispatchView>(token));
        Assert.Equal(("Accepted", "Volatile", "Finished"), (receipt.CommandDispatchStatus, receipt.PersistenceOutcome, receipt.ActorStatus));
    }

    private static WorkflowExecutable EphemeralJob { get; } =
        Ephemeral(ExecutableOf("job", "job", Sequence("sequence", WriteLine("line", Literal("text", "job")))));

    /// <summary>
    /// Counts the reads of executable sources and of activation slots that the Runtime store makes on the call flow of a
    /// request. What the host reads by itself beside the requests, as its look at what its peers published, is not counted.
    /// </summary>
    private sealed class PublicationReads : DbCommandInterceptor
    {
        private static readonly HttpContextAccessor Request = new();
        private int _sources;
        private int _slots;

        internal int Sources => Volatile.Read(ref _sources);
        internal int Slots => Volatile.Read(ref _slots);

        internal void Clear() => (_sources, _slots) = (0, 0);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (Request.HttpContext is null) return ValueTask.FromResult(result);
            if (command.CommandText.Contains(RuntimeArtifactEfModule.SourceReferenceTableName, StringComparison.Ordinal))
                Interlocked.Increment(ref _sources);
            if (command.CommandText.Contains(RuntimeActivationSlotEfModule.TableName, StringComparison.Ordinal))
                Interlocked.Increment(ref _slots);
            return ValueTask.FromResult(result);
        }
    }
}
