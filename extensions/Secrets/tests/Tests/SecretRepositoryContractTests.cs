using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Elsa.Secrets.Persistence;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class SecretRepositoryContractTests
{
    private const string TenantId = "tenant-a";
    private static readonly DateTimeOffset Now = new(2026, 7, 18, 12, 0, 0, TimeSpan.Zero);

    public static TheoryData<string, Func<ISecretRepository>> RepositoryFactories { get; } = new()
    {
        { "In-memory", () => new InMemorySecretRepository() }
    };

    [Theory]
    [MemberData(nameof(RepositoryFactories))]
    public async Task Find_Returns_Deleted_Tombstone(string _, Func<ISecretRepository> repositoryFactory)
    {
        var repository = repositoryFactory();
        var secret = DeletedSecret();

        await repository.TryAddAsync(secret);

        Assert.Equal(SecretStatus.Deleted, (await repository.FindAsync(TenantId, secret.Name))!.Status);
    }

    [Theory]
    [MemberData(nameof(RepositoryFactories))]
    public async Task List_Includes_Deleted_Tombstones(string _, Func<ISecretRepository> repositoryFactory)
    {
        var repository = repositoryFactory();
        var secret = DeletedSecret();

        await repository.TryAddAsync(secret);

        Assert.Equal(
            SecretStatus.Deleted,
            Assert.Single((await repository.ListPageAsync(TenantId, new SecretRepositoryListRequest())).Items).Status);
    }

    [Theory]
    [MemberData(nameof(RepositoryFactories))]
    public async Task TryAdd_Accepts_A_Name_Only_A_Deleted_Secret_Holds(string _, Func<ISecretRepository> repositoryFactory)
    {
        var repository = repositoryFactory();
        var deleted = DeletedSecret();
        await repository.TryAddAsync(deleted);
        var successor = ActiveSecret(deleted.Name);

        Assert.True(await repository.TryAddAsync(successor));

        Assert.Equal(successor.Id, (await repository.FindAsync(TenantId, deleted.Name))!.Id);
        var stored = (await repository.ListPageAsync(TenantId, new SecretRepositoryListRequest())).Items;
        Assert.Equal(new[] { deleted.Id, successor.Id }.Order(), stored.Select(secret => secret.Id).Order());
    }

    [Theory]
    [MemberData(nameof(RepositoryFactories))]
    public async Task TryAdd_Refuses_A_Name_A_Revoked_Secret_Holds(string _, Func<ISecretRepository> repositoryFactory)
    {
        var repository = repositoryFactory();
        var revoked = ActiveSecret("payments.api");
        revoked.Status = SecretStatus.Revoked;
        await repository.TryAddAsync(revoked);

        Assert.False(await repository.TryAddAsync(ActiveSecret(revoked.Name)));

        Assert.Equal(revoked.Id, (await repository.FindAsync(TenantId, revoked.Name))!.Id);
    }

    [Theory]
    [MemberData(nameof(RepositoryFactories))]
    public async Task Find_Returns_A_Deleted_Secret_Only_While_No_Secret_Holds_The_Name(
        string _,
        Func<ISecretRepository> repositoryFactory)
    {
        var repository = repositoryFactory();
        var first = DeletedSecret();
        await repository.TryAddAsync(first);
        var second = ActiveSecret(first.Name);
        Assert.True(await repository.TryAddAsync(second));

        Assert.Equal(SecretStatus.Active, (await repository.FindAsync(TenantId, first.Name))!.Status);

        var holder = (await repository.FindWithRevisionAsync(TenantId, first.Name))!;
        holder.Secret.Status = SecretStatus.Deleted;
        Assert.Equal(SecretRevisionSaveStatus.Saved, (await repository.SaveAsync(holder.Secret, holder.Revision)).Status);

        Assert.Equal(SecretStatus.Deleted, (await repository.FindAsync(TenantId, first.Name))!.Status);
        var deleted = await repository.ListPageAsync(TenantId, new SecretRepositoryListRequest(status: SecretStatus.Deleted));
        Assert.Equal(new[] { first.Id, second.Id }.Order(), deleted.Items.Select(secret => secret.Id).Order());
    }

    [Theory]
    [MemberData(nameof(RepositoryFactories))]
    public async Task A_Writer_That_Loaded_A_Secret_Before_It_Was_Deleted_Cannot_Save_Over_What_Followed(
        string _,
        Func<ISecretRepository> repositoryFactory)
    {
        var repository = repositoryFactory();
        Assert.True(await repository.TryAddAsync(ActiveSecret("payments.api")));
        var late = (await repository.FindWithRevisionAsync(TenantId, "payments.api"))!;
        var deleted = (await repository.FindWithRevisionAsync(TenantId, "payments.api"))!;
        deleted.Secret.Status = SecretStatus.Deleted;
        Assert.Equal(SecretRevisionSaveStatus.Saved, (await repository.SaveAsync(deleted.Secret, deleted.Revision)).Status);

        Assert.Equal(SecretRevisionSaveStatus.NotFound, (await repository.SaveAsync(late.Secret, late.Revision)).Status);
        var successor = ActiveSecret("payments.api");
        Assert.True(await repository.TryAddAsync(successor));
        Assert.Equal(SecretRevisionSaveStatus.Conflict, (await repository.SaveAsync(late.Secret, late.Revision)).Status);

        Assert.Equal(successor.Id, (await repository.FindAsync(TenantId, "payments.api"))!.Id);
    }

    [Theory]
    [MemberData(nameof(RepositoryFactories))]
    public async Task A_Delete_That_Is_Refused_Keeps_The_Secret(string _, Func<ISecretRepository> repositoryFactory)
    {
        var repository = repositoryFactory();
        var restored = DeletedSecret();
        Assert.True(await repository.TryAddAsync(restored));
        restored.Status = SecretStatus.Active;
        Assert.True(await repository.TryAddAsync(restored));
        var loaded = (await repository.FindWithRevisionAsync(TenantId, restored.Name))!;
        loaded.Secret.Status = SecretStatus.Deleted;

        // The first deleted copy already has this id.
        Assert.Equal(SecretRevisionSaveStatus.Conflict, (await repository.SaveAsync(loaded.Secret, loaded.Revision)).Status);

        Assert.Equal(SecretStatus.Active, (await repository.FindAsync(TenantId, restored.Name))!.Status);
    }

    [Theory]
    [MemberData(nameof(RepositoryFactories))]
    public async Task Only_The_First_Of_Two_Writers_That_Loaded_The_Same_Revision_Saves(string _, Func<ISecretRepository> repositoryFactory)
    {
        var repository = repositoryFactory();
        Assert.True(await repository.TryAddAsync(ActiveSecret("payments.api")));
        var first = (await repository.FindWithRevisionAsync(TenantId, "payments.api"))!;
        var second = (await repository.FindWithRevisionAsync(TenantId, "payments.api"))!;
        first.Secret.Description = "first";
        second.Secret.Description = "second";

        var saved = await repository.SaveAsync(first.Secret, first.Revision);

        Assert.Equal(SecretRevisionSaveStatus.Saved, saved.Status);
        Assert.Equal(SecretRevisionSaveStatus.Conflict, (await repository.SaveAsync(second.Secret, second.Revision)).Status);
        var stored = (await repository.FindWithRevisionAsync(TenantId, "payments.api"))!;
        Assert.Equal(("first", saved.Revision), (stored.Secret.Description, stored.Revision));
    }

    [Theory]
    [MemberData(nameof(RepositoryFactories))]
    public async Task Changing_A_Loaded_Or_Added_Secret_Changes_Nothing_Stored(string _, Func<ISecretRepository> repositoryFactory)
    {
        var repository = repositoryFactory();
        var added = ActiveSecret("payments.api");
        added.Versions[0].Payload.Metadata["key"] = "stored";
        Assert.True(await repository.TryAddAsync(added));

        Change(added);
        Change((await repository.FindAsync(TenantId, "payments.api"))!);
        Change(Assert.Single((await repository.ListPageAsync(TenantId, new SecretRepositoryListRequest())).Items));

        var stored = (await repository.FindAsync(TenantId, "payments.api"))!;
        Assert.Equal(SecretStatus.Active, stored.Status);
        Assert.Empty(stored.Tags);
        var version = Assert.Single(stored.Versions);
        Assert.Equal((SecretStatus.Active, "stored"), (version.Status, version.Payload.Metadata["key"]));

        static void Change(Secret secret)
        {
            secret.Tags.Add("changed");
            secret.Versions[0].Payload.Metadata["key"] = "changed";
            secret.Revoke();
            secret.Versions.Add(new SecretVersion { Version = 2 });
        }
    }

    [Theory]
    [MemberData(nameof(RepositoryFactories))]
    public async Task ListPage_CombinesSearchFacetsScopeStatusAndExclusion(
        string _,
        Func<ISecretRepository> repositoryFactory)
    {
        var repository = repositoryFactory();
        await repository.TryAddAsync(ActiveSecret("payments.alpha", "Payments Alpha", scope: "Finance"));
        await repository.TryAddAsync(ActiveSecret("payments.configuration", "Payments Config", SecretStoreNames.Configuration, "Finance"));
        await repository.TryAddAsync(ActiveSecret("payments.other-scope", "Payments Other", scope: "Operations"));
        await repository.TryAddAsync(ActiveSecret("orders.alpha", "Orders Alpha", scope: "Finance"));
        var deleted = ActiveSecret("payments.deleted", "Payments Deleted", scope: "Finance");
        deleted.Status = SecretStatus.Deleted;
        await repository.TryAddAsync(deleted);

        var page = await repository.ListPageAsync(TenantId, new SecretRepositoryListRequest(
            search: "PAYMENTS",
            typeName: SecretTypeNames.Text,
            typeNames: [SecretTypeNames.Text, SecretTypeNames.RsaKey],
            storeName: SecretStoreNames.Encrypted,
            storeNames: [SecretStoreNames.Encrypted],
            scope: "FINANCE",
            status: SecretStatus.Active,
            excludedStatus: SecretStatus.Deleted));

        Assert.Equal(1, page.TotalCount);
        Assert.Equal("payments.alpha", Assert.Single(page.Items).Name);
    }

    [Theory]
    [MemberData(nameof(RepositoryFactories))]
    public async Task ListPage_ActiveOnlyUsesAnExplicitBoundaryAndEveryActiveVersion(
        string _,
        Func<ISecretRepository> repositoryFactory)
    {
        var repository = repositoryFactory();
        await repository.TryAddAsync(ActiveSecret("a.non-expiring"));
        await repository.TryAddAsync(ActiveSecret("b.future", expiresAt: Now.AddMinutes(1)));
        await repository.TryAddAsync(ActiveSecret("c.at-boundary", expiresAt: Now));
        await repository.TryAddAsync(ActiveSecret("d.expired", expiresAt: Now.AddMinutes(-1)));
        await repository.TryAddAsync(ActiveSecret("e.no-versions", versions: []));
        await repository.TryAddAsync(ActiveSecret(
            "f.retired-version",
            versions: [Version(SecretStatus.Retired)]));
        await repository.TryAddAsync(ActiveSecret(
            "g.mixed",
            versions:
            [
                Version(expiresAt: Now.AddMinutes(-1)),
                Version(expiresAt: Now.AddMinutes(1), version: 2)
            ]));
        var inactiveRoot = ActiveSecret("h.inactive-root");
        inactiveRoot.Status = SecretStatus.Revoked;
        await repository.TryAddAsync(inactiveRoot);

        var page = await repository.ListPageAsync(TenantId, new SecretRepositoryListRequest(
            activeOnly: true,
            now: Now,
            take: 20));

        Assert.Equal(
            ["a.non-expiring", "b.future", "g.mixed"],
            page.Items.Select(secret => secret.Name));
        Assert.Equal(3, page.TotalCount);
    }

    [Theory]
    [MemberData(nameof(RepositoryFactories))]
    public async Task ListPage_AppliesCountAndWindowAfterDeterministicOrdering(
        string _,
        Func<ISecretRepository> repositoryFactory)
    {
        var repository = repositoryFactory();
        await repository.TryAddAsync(ActiveSecret("c"));
        await repository.TryAddAsync(ActiveSecret("a"));
        await repository.TryAddAsync(ActiveSecret("b"));

        var page = await repository.ListPageAsync(TenantId, new SecretRepositoryListRequest(skip: 1, take: 1));

        Assert.Equal(3, page.TotalCount);
        Assert.Equal("b", Assert.Single(page.Items).Name);
    }

    [Theory]
    [MemberData(nameof(RepositoryFactories))]
    public async Task TryAdd_RejectsNamesOutsideThePortableNormalizedIdentityDomain(
        string _,
        Func<ISecretRepository> repositoryFactory)
    {
        var repository = repositoryFactory();

        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await repository.TryAddAsync(ActiveSecret("Payments Api")));
    }

    [Theory]
    [MemberData(nameof(RepositoryFactories))]
    public async Task Stored_Casing_Does_Not_Change_Uniqueness_Or_Ordering(string _, Func<ISecretRepository> repositoryFactory)
    {
        var repository = repositoryFactory();
        Assert.True(await repository.TryAddAsync(ActiveSecret("beta")));
        Assert.True(await repository.TryAddAsync(ActiveSecret("Alpha")));
        Assert.False(await repository.TryAddAsync(ActiveSecret("ALPHA")));
        var otherTenant = ActiveSecret("ALPHA");
        otherTenant.TenantId = TenantId.ToUpperInvariant();
        Assert.True(await repository.TryAddAsync(otherTenant));
        Assert.Equal("Alpha", (await repository.FindAsync(TenantId, "alpha"))!.Name);
        Assert.Equal("ALPHA", (await repository.FindAsync(otherTenant.TenantId, "alpha"))!.Name);
        Assert.Equal(new[] { "Alpha", "beta" }, (await repository.ListPageAsync(TenantId, new SecretRepositoryListRequest())).Items.Select(secret => secret.Name));
    }

    [Fact]
    public void ListRequest_RejectsUnboundedOrNondeterministicInputsAndDefensivelyCopiesFacets()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new SecretRepositoryListRequest(skip: -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SecretRepositoryListRequest(take: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new SecretRepositoryListRequest(take: SecretRepositoryListRequest.MaximumTake + 1));
        Assert.Throws<ArgumentException>(() => new SecretRepositoryListRequest(typeNames: [""]));
        Assert.Throws<ArgumentException>(() => new SecretRepositoryListRequest(
            typeNames: Enumerable.Range(0, SecretRepositoryListRequest.MaximumFacetValues + 1).Select(index => index.ToString()).ToArray()));
        Assert.Throws<ArgumentException>(() => new SecretRepositoryListRequest(activeOnly: true));
        Assert.Throws<ArgumentException>(() => new SecretRepositoryListRequest(
            search: new string('x', SecretRepositoryListRequest.MaximumSearchLength + 1)));

        var mutable = new List<string> { SecretTypeNames.Text, SecretTypeNames.Text.ToUpperInvariant() };
        var request = new SecretRepositoryListRequest(typeNames: mutable);
        mutable.Clear();

        Assert.Equal([SecretTypeNames.Text], request.TypeNames, StringComparer.OrdinalIgnoreCase);
    }

    private static Secret DeletedSecret()
    {
        var secret = ActiveSecret("payments.api");
        secret.Status = SecretStatus.Deleted;
        return secret;
    }

    private static Secret ActiveSecret(
        string name,
        string? displayName = null,
        string storeName = SecretStoreNames.Encrypted,
        string? scope = null,
        DateTimeOffset? expiresAt = null,
        IList<SecretVersion>? versions = null) => new()
    {
        TenantId = TenantId,
        Name = name,
        DisplayName = displayName ?? name,
        TypeName = SecretTypeNames.Text,
        StoreName = storeName,
        Scope = scope,
        Versions = versions ?? [Version(expiresAt: expiresAt)]
    };

    private static SecretVersion Version(
        SecretStatus status = SecretStatus.Active,
        DateTimeOffset? expiresAt = null,
        int version = 1) => new()
    {
        Version = version,
        Status = status,
        ExpiresAt = expiresAt,
        Payload = SecretPayload.FromValue("v1")
    };
}
