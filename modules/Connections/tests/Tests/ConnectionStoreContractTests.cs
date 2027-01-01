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
    public async Task Changes_to_nested_values_stay_private_until_saved()
    {
        var original = NewDocument();
        var key = $"{_name}-key";
        var replacement = $"{_name}-replacement";
        var unsaved = $"{_name}-unsaved";
        original.Definition.Settings["Host"] = "mail.test";
        original.Definition.SecretFields["key"] = new() { SecretName = key };
        original.Definition.SecretFields["Key"] = new() { SecretName = key.ToUpperInvariant() };
        original.Definition.Tags.Add("mail");
        Assert.True(await store.TryAddAsync(original));

        original.Definition.Settings.Clear();
        original.Definition.SecretFields["key"].SecretName = unsaved;
        original.Definition.Tags.Clear();
        original.State.Version++;

        var listed = Assert.Single(await store.ListAsync(Tenant, new ConnectionQuery { Search = _name }));
        Assert.Equal("mail.test", listed.Definition.Settings["host"]);
        Assert.Equal(key, listed.Definition.SecretFields["key"].SecretName);
        Assert.Equal(key.ToUpperInvariant(), listed.Definition.SecretFields["Key"].SecretName);
        Assert.Equal("mail", Assert.Single(listed.Definition.Tags));
        Assert.Equal(0, listed.State.Version);

        listed.Definition.SecretFields["key"].SecretName = replacement;
        Assert.False(await store.IsSecretReferencedAsync(Tenant, replacement));
        await store.SaveAsync(listed);
        listed.Definition.SecretFields.Clear();

        var saved = (await store.FindAsync(Tenant, _name))!;
        Assert.Equal(replacement, saved.Definition.SecretFields["key"].SecretName);
        saved.Definition.SecretFields["Key"].SecretName = unsaved;
        Assert.True(await store.IsSecretReferencedAsync(Tenant, key));
        Assert.True(await store.IsSecretReferencedAsync(Tenant, replacement));
        Assert.False(await store.IsSecretReferencedAsync(Tenant, unsaved));
    }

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

    [Theory]
    [InlineData("incarnation-a", "incarnation-b")]
    [InlineData("incarnation", "INCARNATION")]
    [InlineData("", "new-known-incarnation")]
    [InlineData("known", "")]
    public async Task An_earlier_revision_cannot_overwrite_or_delete_a_replacement_with_the_same_version(string oldIdentity, string newIdentity)
    {
        var original = NewDocument();
        original.Definition.IncarnationId = oldIdentity;
        original.Definition.SecretFields["token"] = new() { SecretName = "stale-secret" };
        Assert.True(await store.TryAddAsync(original));
        var stale = (await store.FindAsync(Tenant, _name))!;
        Assert.True(await store.DeleteAsync(Tenant, _name));
        var replacement = NewDocument();
        replacement.Definition.IncarnationId = newIdentity;
        replacement.Definition.SecretFields["token"] = new() { SecretName = "replacement-secret" };
        Assert.True(await store.TryAddAsync(replacement));
        var staleRevision = stale.GetRevision();
        stale.Definition.DisplayName = "Stale overwrite";

        await Assert.ThrowsAsync<ConnectionConflictException>(() => store.SaveAsync(stale).AsTask());
        Assert.False(await store.TryDeleteAsync(Tenant, _name, staleRevision));

        var saved = (await store.FindAsync(Tenant, _name))!;
        Assert.Equal(newIdentity, saved.Definition.IncarnationId);
        Assert.Equal(replacement.State.Version, saved.State.Version);
        Assert.Equal(replacement.Definition.DisplayName, saved.Definition.DisplayName);
        Assert.True(await store.IsSecretReferencedAsync(Tenant, "replacement-secret"));
        Assert.False(await store.IsSecretReferencedAsync(Tenant, "stale-secret"));
        saved.Definition.DisplayName = "Valid subsequent save";
        await store.SaveAsync(saved);
        var updated = (await store.FindAsync(Tenant, _name))!;
        Assert.Equal("Valid subsequent save", updated.Definition.DisplayName);
        Assert.True(await store.TryDeleteAsync(Tenant, _name, updated.GetRevision()));
        Assert.False(await store.IsSecretReferencedAsync(Tenant, "replacement-secret"));
    }

    [Fact]
    public async Task SaveAsync_CannotChangeAKnownCreationIdentityAtTheCurrentRevision()
    {
        var original = NewDocument();
        original.Definition.IncarnationId = "original-incarnation";
        Assert.True(await store.TryAddAsync(original));
        var changed = (await store.FindAsync(Tenant, _name))!;
        changed.Definition.IncarnationId = "invented-incarnation";
        await Assert.ThrowsAsync<ConnectionConflictException>(() => store.SaveAsync(changed).AsTask());
        Assert.Equal("original-incarnation", (await store.FindAsync(Tenant, _name))!.Definition.IncarnationId);
    }

    [Fact]
    public async Task A_stale_delete_preserves_a_newer_version_of_the_same_connection()
    {
        var loaded = await AddAndLoadAsync();
        var addedRevision = loaded.GetRevision();
        loaded.Definition.DisplayName = "Saved since";
        await store.SaveAsync(loaded);

        Assert.False(await store.TryDeleteAsync(Tenant, _name, addedRevision));

        Assert.Equal("Saved since", (await store.FindAsync(Tenant, _name))!.Definition.DisplayName);
    }

    [Fact]
    public async Task A_conditional_delete_reports_a_missing_connection()
    {
        Assert.False(await store.TryDeleteAsync(Tenant, _name, new ConnectionRevision("", 0)));
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("current", int.MaxValue)]
    public async Task A_matching_delete_works_at_the_initial_and_last_version(string identity, int version)
    {
        var document = NewDocument();
        document.Definition.IncarnationId = identity;
        document.State.Version = version;
        Assert.True(await store.TryAddAsync(document));
        var stored = (await store.FindAsync(Tenant, _name))!;
        Assert.Equal(version, stored.State.Version);
        Assert.True(await store.TryDeleteAsync(Tenant, _name, document.GetRevision()));
        Assert.Null(await store.FindAsync(Tenant, _name));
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
