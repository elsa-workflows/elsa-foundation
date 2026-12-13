using System.Text.Json.Nodes;
using Elsa.ActorFoundation.Hosting;
using Elsa.ActorFoundation.TestSupport;
using Elsa.Persistence.Core.Models;
using Elsa.Workflows.Runtime.Core.UserTasks;
using Elsa.Workflows.Runtime.KernelHosting;
using Kernel.Foundation.Contracts;
using Kernel.Native;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Elsa.Workflows.Runtime.KernelHost.Tests;

/// <summary>
/// Architect finding N3 on #6876: the kernel's user-task runtime reads a run's committed checkpoint through the foundation's
/// <see cref="IActorCommittedStateReads"/> (spec 1266), bound with the ingress when the shell opens its foundation.
/// </summary>
/// <remarks>The ordinary-tenant cases use contract scopes, which do not bind the process-wide Embedded tenant; the isolated
/// case derives its scope from the suite's configured host tenant, as the kernel host tests bind it.</remarks>
public sealed class KernelUserTaskRuntimeReadTests
{
    private const string TenantId = "tenant-a";
    private static readonly NativeUserTaskRecipient Recipient = new(new ActorRef("run-1"), "frame-1", "wait-1", "task-1");
    private static readonly NativeUserTaskRequest Request = new("Review", null, null, null, ["Approve"], [], new JsonObject(), null, null);

    [Fact]
    public async Task OpenReadsTheCommittedCheckpointInTheRuntimeTenant()
    {
        var tenant = ContractScopes.Bind(TenantId);
        var reads = new Reads(new CommittedActorCheckpoint(null, ActorStatus.Finished, Parked: false));
        var runtime = Runtime(tenant);
        runtime.Bind(null!, reads);

        Assert.False(await runtime.OpenAsync(TenantId, Recipient, "review", Request, CancellationToken.None));

        var read = Assert.Single(reads.StateReads);
        Assert.Equal(tenant, read.Scope);
        Assert.Equal(Recipient.Actor, read.Actor);
    }

    [Fact]
    public async Task AParkedCheckpointKeepsTheTaskPendingRecovery()
    {
        var runtime = Runtime(ContractScopes.Bind(TenantId));
        var reads = new Reads(new CommittedActorCheckpoint(null, ActorStatus.Running, Parked: true));
        runtime.Bind(null!, reads);

        var error = await Assert.ThrowsAsync<UserTaskException>(async () =>
            await runtime.SettleAsync(TenantId, Recipient, "completion-1", CancellationToken.None));
        Assert.Equal("unavailable", error.Code);
        Assert.Single(reads.StateReads);
    }

    [Fact]
    public async Task AnIsolatedScopeReadsNoTaskCheckpoint()
    {
        var reads = new Reads(new CommittedActorCheckpoint(null, ActorStatus.Running, Parked: true));
        var isolated = EmbeddedTenant.Isolate(EmbeddedTenant.Bind(PersistenceScope.DefaultValue), "workflow-test-run");
        var runtime = Runtime(isolated);
        runtime.Bind(null!, reads);

        Assert.Null(await runtime.SettleAsync(isolated.Tenant, Recipient, "completion-1", CancellationToken.None));
        Assert.Empty(reads.StateReads);
    }

    [Fact]
    public async Task ReadsBeforeTheFoundationOpensAreUnavailable()
    {
        var runtime = Runtime(ContractScopes.Bind(TenantId));

        var error = await Assert.ThrowsAsync<UserTaskException>(async () =>
            await runtime.OpenAsync(TenantId, Recipient, "review", Request, CancellationToken.None));
        Assert.Equal("unavailable", error.Code);
    }

    [Fact]
    public void AFoundationWithoutCommittedStateReadsRefusesUserTaskWaits()
    {
        var runtime = Runtime(ContractScopes.Bind(TenantId));

        var error = Assert.Throws<InvalidOperationException>(() => runtime.Bind(null!, new PlainReads()));
        Assert.Equal("This store does not support Actor user task waits.", error.Message);
    }

    private static KernelUserTaskRuntime Runtime(BoundScope tenant) =>
        new(null!, new PersistenceScope(tenant.Tenant), tenant, TimeProvider.System, NullLogger<KernelUserTaskRuntime>.Instance);

    private class PlainReads : IActorReads
    {
        public ValueTask<ActorView?> GetAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<Page<ActorView>> ListAsync(BoundScope scope, ActorQuery query, PageToken? from = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<Page<JournalEntry>> TailAsync(BoundScope scope, ActorRef actor, PageToken? from = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public ValueTask<Page<DeliveryView>> InboxAsync(BoundScope scope, ActorRef actor, PageToken? from = null, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class Reads(CommittedActorCheckpoint checkpoint) : PlainReads, IActorCommittedStateReads
    {
        public List<(BoundScope Scope, ActorRef Actor)> StateReads { get; } = [];

        public ValueTask<CommittedActorCheckpoint?> ReadCommittedStateAsync(BoundScope scope, ActorRef actor, CancellationToken cancellationToken = default)
        {
            StateReads.Add((scope, actor));
            return ValueTask.FromResult<CommittedActorCheckpoint?>(checkpoint);
        }
    }
}
