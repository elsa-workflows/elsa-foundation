using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

internal sealed partial class DeliveryTransaction
{
    public Task<string?> FindStartedAsync(string tenant, string operationDigest, CancellationToken token) =>
        store.FindStartedAsync(tenant, operationDigest, token);

    public Task<string?> TryCreateRootAsync(string tenant, string operationDigest, RootCreation root, TimeSpan keepFor, CancellationToken token) =>
        store.TryCreateRootAsync(tenant, operationDigest, root, keepFor, token);

    private Task CreateRootAsync(string tenant, RootCreation root, CancellationToken token) => store.CreateRootAsync(tenant, root, token);

    public Task RecordPreparationAsync(PreparedRootStart prepared, string? executable, CancellationToken token) =>
        PreparedStarts.RecordAsync(store.Engine, prepared, executable, token);

    public Task<bool> TryRemovePreparationAsync(PreparedRootStart prepared, CancellationToken token) =>
        PreparedStarts.TryRemoveAsync(store.Engine, prepared, token);

    public Task<int> RemoveExpiredPreparationsAsync(string tenant, long now, CancellationToken token) =>
        PreparedStarts.RemoveExpiredAsync(store.Engine, tenant, now, token);

    public Task<bool> IsBornAsync(PreparedRootStart prepared, CancellationToken token) => PreparedStarts.IsBornAsync(store.Engine, prepared, token);

    public Task<RootStartProof> ReadProofAsync(PreparedRootStart prepared, CancellationToken token) =>
        PreparedStarts.ReadProofAsync(store.Engine, prepared, token);

    public Task<bool> HasLiveExecutableAsync(string tenant, string executable, CancellationToken token) =>
        PreparedStarts.HasLiveExecutableAsync(store.Engine, tenant, executable, token);

    public Task<PreparedRootResponse?> ReadResponseAsync(PreparedRootStart prepared, string key, CancellationToken token) =>
        PreparedStarts.ReadRetainedRootResponseAsync(store.Engine, prepared, key, token);
}
