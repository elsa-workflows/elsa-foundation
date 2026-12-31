using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa.Connections.Tests;

public sealed class ConnectionStoreCapabilitiesTests
{
    [Fact]
    public async Task The_default_store_identifies_its_disposable_storage()
    {
        await using var provider = ConnectionsTestComposition.CreateProvider();
        var capabilities = await provider.GetRequiredService<IConnectionStore>().GetCapabilitiesAsync();
        Assert.Equal("in-memory", capabilities.Provider);
        Assert.False(capabilities.IsDurable);
    }

    [Fact]
    public async Task An_existing_contribution_cannot_silently_claim_durability()
    {
        IConnectionStore store = new LegacyConnectionStore();
        var capabilities = await store.GetCapabilitiesAsync();
        Assert.Equal("unspecified", capabilities.Provider);
        Assert.False(capabilities.IsDurable);
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await store.GetCapabilitiesAsync(cancellation.Token));
    }

    private sealed class LegacyConnectionStore : IConnectionStore
    {
        public ValueTask<ConnectionDocument?> FindAsync(string tenantId, string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<IReadOnlyList<ConnectionDocument>> ListAsync(string tenantId, ConnectionQuery? query = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<bool> IsSecretReferencedAsync(string tenantId, string secretName, string? excludedConnectionName = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<bool> TryAddAsync(ConnectionDocument document, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask SaveAsync(ConnectionDocument document, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> DeleteAsync(string tenantId, string name, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> TryDeleteAsync(string tenantId, string name, ConnectionRevision expected, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
