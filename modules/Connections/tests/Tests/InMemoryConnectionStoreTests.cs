using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Xunit;
using Elsa.Connections.Core.Persistence;

namespace Elsa.Connections.Tests;

public sealed class InMemoryConnectionStoreTests() : ConnectionStoreContractTests(new InMemoryConnectionStore())
{
    [Theory]
    [InlineData("tenant-a", "Shared", "TENANT-A", "shared")]
    [InlineData("tenant-a", "Shared", "tenant-a ", "shared")]
    [InlineData("tenant-a\u001fbranch", "shared", "tenant-a", "branch\u001fshared")]
    public async Task Independent_tenant_and_name_pairs_keep_their_own_lifecycle(string firstTenant, string firstName, string secondTenant, string secondName)
    {
        var store = new InMemoryConnectionStore();
        Assert.True(await store.TryAddAsync(Document(firstTenant, firstName)));
        Assert.False(await store.TryAddAsync(Document(firstTenant, firstName.ToUpperInvariant())));
        Assert.True(await store.TryAddAsync(Document(secondTenant, secondName)));

        var first = (await store.FindAsync(firstTenant, firstName.ToUpperInvariant()))!;
        first.Definition.DisplayName = "Updated first";
        await store.SaveAsync(first);
        Assert.Equal(secondTenant, (await store.FindAsync(secondTenant, secondName))!.Definition.DisplayName);
        Assert.Equal(firstTenant, Assert.Single(await store.ListAsync(firstTenant)).Definition.TenantId);
        Assert.Equal(secondTenant, Assert.Single(await store.ListAsync(secondTenant)).Definition.TenantId);

        Assert.False(await store.TryDeleteAsync(firstTenant, firstName, new ConnectionRevision("", 0)));
        Assert.True(await store.TryDeleteAsync(firstTenant, firstName, new ConnectionRevision("", 1)));
        Assert.NotNull(await store.FindAsync(secondTenant, secondName));
        Assert.True(await store.TryDeleteAsync(secondTenant, secondName, new ConnectionRevision("", 0)));
    }

    [Theory]
    [InlineData("tenant-a", "shared", "TENANT-A", "shared")]
    [InlineData("tenant-a\u001fbranch", "shared", "tenant-a", "branch\u001fshared")]
    public async Task An_unstored_tenant_and_name_pair_cannot_read_save_or_delete_another(string storedTenant, string storedName, string otherTenant, string otherName)
    {
        var store = new InMemoryConnectionStore();
        Assert.True(await store.TryAddAsync(Document(storedTenant, storedName)));

        Assert.Null(await store.FindAsync(otherTenant, otherName));
        await Assert.ThrowsAsync<ConnectionConflictException>(() => store.SaveAsync(Document(otherTenant, otherName)).AsTask());
        Assert.False(await store.TryDeleteAsync(otherTenant, otherName, new ConnectionRevision("", 0)));
        Assert.False(await store.DeleteAsync(otherTenant, otherName));
        Assert.NotNull(await store.FindAsync(storedTenant, storedName));
    }

    private static ConnectionDocument Document(string tenant, string name) => new()
    {
        Definition = new ConnectionDefinition { TenantId = tenant, Name = name, DisplayName = tenant },
        State = new ConnectionState { Version = 0 }
    };
}
