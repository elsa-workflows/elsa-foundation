using Elsa.Connections.Core;
using Elsa.Connections.Core.Management;
using Elsa.Connections.Core.Persistence;
using Xunit;

namespace Elsa.Connections.Tests;

/// <summary>
/// Every provider runs these checks for inserts, versioned saves and deletes.
/// Read the version before saving because some stores update the document in place.
/// </summary>
public abstract class ConnectionStoreContractTests(IConnectionStore store)
{
    private const string Tenant = "tenant-a";
    private static readonly CancellationToken CancelledToken = new(canceled: true);

    // A durable store may share one database across tests, so each test gets its own name.
    private readonly string _name = $"contract-{Guid.NewGuid():N}";

    [Fact]
    public async Task A_cancelled_add_leaves_the_connection_name_available()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            store.TryAddAsync(NewDocument(), CancelledToken).AsTask());

        Assert.True(await store.TryAddAsync(NewDocument()));
    }

    [Fact]
    public async Task A_cancelled_save_preserves_the_connection_and_its_revision()
    {
        var document = await AddAndLoadAsync();
        var originalDisplayName = document.Definition.DisplayName;
        var revision = document.GetRevision();
        document.Definition.DisplayName = "Cancelled edit";

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.SaveAsync(document, CancelledToken).AsTask());

        var stored = (await store.FindAsync(Tenant, _name))!;
        Assert.Equal(revision, stored.GetRevision());
        Assert.Equal(originalDisplayName, stored.Definition.DisplayName);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_cancelled_delete_keeps_the_connection(bool checkRevision)
    {
        var revision = (await AddAndLoadAsync()).GetRevision();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => checkRevision
            ? store.TryDeleteAsync(Tenant, _name, revision, CancelledToken)
            : store.DeleteAsync(Tenant, _name, CancelledToken));

        Assert.Equal(revision, (await store.FindAsync(Tenant, _name))!.GetRevision());
    }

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

    public static IEnumerable<object[]> IdentityChanges =>
        ConnectionStoreScenarios.IdentityChanges.Select(pair => new object[] { pair.OldIdentity, pair.NewIdentity });

    [Theory]
    [MemberData(nameof(IdentityChanges))]
    public Task An_earlier_revision_cannot_overwrite_or_delete_a_replacement_with_the_same_version(string oldIdentity, string newIdentity) =>
        ConnectionStoreScenarios.VerifyReplacementAsync(store, store, Tenant, oldIdentity, newIdentity);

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
        var secret = $"{_name}-secret";
        loaded.Definition.SecretFields["token"] = new() { SecretName = secret };
        loaded.Definition.DisplayName = "Saved since";
        await store.SaveAsync(loaded);

        await ConnectionStoreScenarios.VerifyVersionedDeleteAsync(store, store, Tenant, _name, secret, "Saved since");
    }

    [Fact]
    public async Task A_conditional_delete_reports_a_missing_connection()
    {
        Assert.False(await store.TryDeleteAsync(Tenant, _name, new ConnectionRevision("", 0)));
    }

    [Fact]
    public async Task A_matching_delete_works_at_the_initial_version()
    {
        var stored = await AddAndLoadAsync();
        Assert.Equal(0, stored.State.Version);

        Assert.True(await store.TryDeleteAsync(Tenant, _name, new ConnectionRevision("", 0)));
        Assert.Null(await store.FindAsync(Tenant, _name));
    }

    [Fact]
    public Task A_delete_at_the_version_limit_checks_identity_and_removes_the_secret_reference() =>
        ConnectionStoreScenarios.VerifyDeleteAtVersionLimitAsync(store, store, Tenant);

    [Fact]
    public Task Excluding_a_connection_counts_only_other_references_in_the_same_tenant() =>
        ConnectionStoreScenarios.VerifyReferenceExclusionAsync(store, store);

    private async Task<ConnectionDocument> AddAndLoadAsync()
    {
        Assert.True(await store.TryAddAsync(NewDocument()));

        return (await store.FindAsync(Tenant, _name))!;
    }

    private ConnectionDocument NewDocument() => ConnectionStoreScenarios.NewDocument(Tenant, _name);
}
