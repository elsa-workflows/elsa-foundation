using Elsa.Workflows.Runtime.KernelHosting;
using Kernel.Foundation.Hosting;
using Kernel.Native;
using Kernel.WorkflowActor;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Contract = Kernel.Foundation.Contracts;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

internal static class RetentionSweep
{
    /// <summary>Deletes finished runs at once: what the retention worker of the shell does a minute after its windows change.</summary>
    internal static async Task DeleteFinishedRunsAsync(this EngineStoreAccess store, IServiceProvider services, Contract.BoundScope tenant,
        CancellationToken token)
    {
        var policy = await store.RetentionPolicies.ReadRetentionPolicyAsync(tenant, token);
        var applied = await store.RetentionPolicies.TryApplyRetentionPolicyAsync(tenant, policy.Revision, new(Finished: TimeSpan.Zero),
            long.MaxValue, cancellationToken: token);
        Assert.Equal(Contract.ActorRetentionPolicyChangeOutcome.Applied, applied.Outcome);
        var actor = new WorkflowActor([new NativeExecutionModel(services.GetRequiredService<KernelServing>().Registry, new FixtureNativeOptions())]);
        Assert.InRange((await store.RetentionPolicies.DeleteExpiredAsync(tenant, actor, 100, cancellationToken: token)).Deleted, 1, 100);
    }
}
