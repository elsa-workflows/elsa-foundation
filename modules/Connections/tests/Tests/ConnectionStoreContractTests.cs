using Elsa.Connections.Core;
using Elsa.Connections.Core.Http;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Persistence;
using Elsa.Connections.Core.Types;
using Xunit;

namespace Elsa.Connections.Tests;

/// <summary>
/// Every provider runs these checks for inserts, versioned saves and deletes.
/// Read the version before saving because some stores update the document in place.
/// </summary>
public abstract class ConnectionStoreContractTests(IConnectionStore store)
{
    private const string Tenant = "tenant-a";
    // A durable store may share one database across tests, so each test gets its own name.
    private readonly string _name = $"contract-{Guid.NewGuid():N}";

    [Fact]
    public async Task SaveAsync_StoresTheDocumentAndIncrementsItsVersion()
    {
        var loaded = await AddAndLoadAsync();
        var expectedVersion = loaded.State.Version + 1;
        loaded.Definition.DisplayName = "Saved";

        await store.SaveAsync(loaded);

        var stored = await store.FindAsync(Tenant, _name);
        Assert.Equal(expectedVersion, stored!.State.Version);
        Assert.Equal("Saved", stored.Definition.DisplayName);
    }

    [Fact]
    public async Task SaveAsync_RejectsAStaleDocumentAndWritesNothing()
    {
        var first = await AddAndLoadAsync();
        var stale = await store.FindAsync(Tenant, _name);
        first.Definition.DisplayName = "Winner";
        await store.SaveAsync(first);
        var winnerVersion = (await store.FindAsync(Tenant, _name))!.State.Version;
        stale!.Definition.DisplayName = "Loser";

        await Assert.ThrowsAsync<ConnectionConflictException>(() => store.SaveAsync(stale).AsTask());

        var stored = await store.FindAsync(Tenant, _name);
        Assert.Equal(winnerVersion, stored!.State.Version);
        Assert.Equal("Winner", stored.Definition.DisplayName);
    }

    [Fact]
    public async Task SaveAsync_AfterDeleteThrowsConflictAndDoesNotRecreateTheDocument()
    {
        var loaded = await AddAndLoadAsync();
        Assert.True(await store.DeleteAsync(Tenant, _name));

        await Assert.ThrowsAsync<ConnectionConflictException>(() => store.SaveAsync(loaded).AsTask());

        Assert.Null(await store.FindAsync(Tenant, _name));
    }

    [Fact]
    public async Task DeleteAsync_AtTheExpectedVersionDeletesTheDocument()
    {
        var loaded = await AddAndLoadAsync();

        Assert.True(await store.DeleteAsync(Tenant, _name, loaded.State.Version));

        Assert.Null(await store.FindAsync(Tenant, _name));
    }

    [Theory]
    [InlineData("incarnation-a", "incarnation-b")]
    [InlineData("incarnation", "INCARNATION")]
    [InlineData("", "new-known-incarnation")]
    public async Task SaveAsync_CannotRestoreADeletedIncarnationWhenTheRevisionRepeats(string oldIdentity, string newIdentity)
    {
        var original = NewDocument(); original.Definition.IncarnationId = oldIdentity;
        original.Definition.SecretFields["token"] = new() { SecretName = "stale-secret" };
        Assert.True(await store.TryAddAsync(original));
        var stale = (await store.FindAsync(Tenant, _name))!;
        Assert.True(await store.DeleteAsync(Tenant, _name));
        var replacement = NewDocument(); replacement.Definition.IncarnationId = newIdentity;
        replacement.Definition.SecretFields["token"] = new() { SecretName = "replacement-secret" };
        Assert.True(await store.TryAddAsync(replacement));
        stale.Definition.DisplayName = "Stale overwrite";

        await Assert.ThrowsAsync<ConnectionConflictException>(() => store.SaveAsync(stale).AsTask());

        var saved = (await store.FindAsync(Tenant, _name))!;
        Assert.Equal(newIdentity, saved.Definition.IncarnationId);
        Assert.Equal(replacement.State.Version, saved.State.Version);
        Assert.Equal(replacement.Definition.DisplayName, saved.Definition.DisplayName);
        Assert.True(await store.IsSecretReferencedAsync(Tenant, "replacement-secret"));
        Assert.False(await store.IsSecretReferencedAsync(Tenant, "stale-secret"));
        saved.Definition.DisplayName = "Valid subsequent save";
        await store.SaveAsync(saved);
        Assert.Equal("Valid subsequent save", (await store.FindAsync(Tenant, _name))!.Definition.DisplayName);
    }

    [Fact]
    public async Task SaveAsync_CannotChangeAKnownCreationIdentityAtTheCurrentRevision()
    {
        var original = NewDocument(); original.Definition.IncarnationId = "original-incarnation";
        Assert.True(await store.TryAddAsync(original));
        var changed = (await store.FindAsync(Tenant, _name))!;
        changed.Definition.IncarnationId = "invented-incarnation";
        await Assert.ThrowsAsync<ConnectionConflictException>(() => store.SaveAsync(changed).AsTask());
        Assert.Equal("original-incarnation", (await store.FindAsync(Tenant, _name))!.Definition.IncarnationId);
    }

    [Fact]
    public async Task TryAddAsync_StoresTheDocumentAtItsOwnVersion()
    {
        var document = NewDocument();
        var addedVersion = document.State.Version;

        Assert.True(await store.TryAddAsync(document));

        Assert.True(await store.DeleteAsync(Tenant, _name, addedVersion));
        Assert.Null(await store.FindAsync(Tenant, _name));
    }

    [Fact]
    public async Task DeleteAsync_AtAnOlderVersionKeepsTheDocumentSavedSince()
    {
        var loaded = await AddAndLoadAsync();
        var addedVersion = loaded.State.Version;
        loaded.Definition.DisplayName = "Saved since";
        await store.SaveAsync(loaded);

        Assert.False(await store.DeleteAsync(Tenant, _name, addedVersion));

        Assert.Equal("Saved since", (await store.FindAsync(Tenant, _name))!.Definition.DisplayName);
    }

    [Fact]
    public async Task DeleteAsync_WithAnExpectedVersionReturnsFalseWhenThereIsNoDocument()
    {
        Assert.False(await store.DeleteAsync(Tenant, _name, expectedVersion: 0));
    }

    private async Task<ConnectionDocument> AddAndLoadAsync()
    {
        Assert.True(await store.TryAddAsync(NewDocument()));

        return (await store.FindAsync(Tenant, _name))!;
    }

    private ConnectionDocument NewDocument() => new()
    {
        Definition = new ConnectionDefinition
        {
            TenantId = Tenant,
            Name = _name,
            DisplayName = _name,
            TypeName = ConnectionTypeNames.Http,
            AuthScheme = HttpAuthSchemes.Bearer
        },
        State = new ConnectionState { CreatedAt = DateTimeOffset.UnixEpoch }
    };
}
