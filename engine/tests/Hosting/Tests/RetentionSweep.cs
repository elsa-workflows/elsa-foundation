using Elsa.Workflows.Engine.Serving;
using Elsa.Workflows.Engine.Hosting;
using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Model;
using Elsa.Workflows.Engine.Model.WorkflowActors;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Hosting.Tests;

internal static class RetentionSweep
{
    /// <summary>Deletes finished runs at once: what the retention worker of the shell does a minute after its windows change.</summary>
    internal static async Task DeleteFinishedRunsAsync(this EngineStoreAccess store, IServiceProvider services, ActorCore.BoundScope tenant,
        CancellationToken token)
    {
        var policy = await store.RetentionPolicies.ReadRetentionPolicyAsync(tenant, token);
        var applied = await store.RetentionPolicies.TryApplyRetentionPolicyAsync(tenant, policy.Revision, new(Finished: TimeSpan.Zero),
            long.MaxValue, cancellationToken: token);
        Assert.Equal(Contract.ActorRetentionPolicyChangeOutcome.Applied, applied.Outcome);
        var actor = new WorkflowActor([new NativeExecutionModel(services.GetRequiredService<EngineServing>().Registry, new FixtureNativeOptions())]);
        Assert.InRange((await store.RetentionPolicies.DeleteExpiredAsync(tenant, actor, 100, cancellationToken: token)).Deleted, 1, 100);
    }
}
