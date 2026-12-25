using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Xunit;

namespace Elsa.Secrets.Tests;

/// <summary>What every <see cref="ISecretRepository"/> has to do; a test class per implementation runs it.</summary>
public abstract class SecretRepositoryContractTests
{
    protected const string TenantId = "tenant-a";
    private static readonly DateTimeOffset Now = new(2026, 7, 18, 12, 0, 0, TimeSpan.Zero);

    protected abstract ISecretRepository Repository { get; }

    [Fact]
    public async Task Find_Returns_Deleted_Tombstone()
    {
        var secret = DeletedSecret();

        await Repository.TryAddAsync(secret);

        Assert.Equal(SecretStatus.Deleted, (await Repository.FindAsync(TenantId, secret.Name))!.Status);
    }

    [Fact]
    public async Task List_Includes_Deleted_Tombstones()
    {
        var secret = DeletedSecret();

        await Repository.TryAddAsync(secret);

        Assert.Equal(
            SecretStatus.Deleted,
            Assert.Single((await Repository.ListPageAsync(TenantId, new SecretRepositoryListRequest())).Items).Status);
    }

    [Fact]
    public async Task TryAdd_Accepts_A_Name_Only_A_Deleted_Secret_Holds()
    {
        var deleted = DeletedSecret();
        await Repository.TryAddAsync(deleted);
        var successor = ActiveSecret(deleted.Name);

        Assert.True(await Repository.TryAddAsync(successor));

        Assert.Equal(successor.Id, (await Repository.FindAsync(TenantId, deleted.Name))!.Id);
        var stored = (await Repository.ListPageAsync(TenantId, new SecretRepositoryListRequest())).Items;
        Assert.Equal(new[] { deleted.Id, successor.Id }.Order(), stored.Select(secret => secret.Id).Order());
    }

    [Fact]
    public async Task TryAdd_Refuses_A_Name_A_Revoked_Secret_Holds()
    {
        var revoked = ActiveSecret("payments.api");
        revoked.Status = SecretStatus.Revoked;
        await Repository.TryAddAsync(revoked);

        Assert.False(await Repository.TryAddAsync(ActiveSecret(revoked.Name)));

        Assert.Equal(revoked.Id, (await Repository.FindAsync(TenantId, revoked.Name))!.Id);
    }

    [Fact]
    public async Task Find_Returns_A_Deleted_Secret_Only_While_No_Secret_Holds_The_Name()
    {
        var first = DeletedSecret();
        await Repository.TryAddAsync(first);
        var second = ActiveSecret(first.Name);
        Assert.True(await Repository.TryAddAsync(second));

        Assert.Equal(SecretStatus.Active, (await Repository.FindAsync(TenantId, first.Name))!.Status);

        var holder = (await Repository.FindWithRevisionAsync(TenantId, first.Name))!;
        holder.Secret.Status = SecretStatus.Deleted;
        Assert.Equal(SecretRevisionSaveStatus.Saved, (await Repository.SaveAsync(holder.Secret, holder.Revision)).Status);

        Assert.Equal(SecretStatus.Deleted, (await Repository.FindAsync(TenantId, first.Name))!.Status);
        var deleted = await Repository.ListPageAsync(TenantId, new SecretRepositoryListRequest(status: SecretStatus.Deleted));
        Assert.Equal(new[] { first.Id, second.Id }.Order(), deleted.Items.Select(secret => secret.Id).Order());
    }

    [Fact]
    public async Task A_Writer_That_Loaded_A_Secret_Before_It_Was_Deleted_Cannot_Save_Over_What_Followed()
    {
        Assert.True(await Repository.TryAddAsync(ActiveSecret("payments.api")));
        var late = (await Repository.FindWithRevisionAsync(TenantId, "payments.api"))!;
        var deleted = (await Repository.FindWithRevisionAsync(TenantId, "payments.api"))!;
        deleted.Secret.Status = SecretStatus.Deleted;
        Assert.Equal(SecretRevisionSaveStatus.Saved, (await Repository.SaveAsync(deleted.Secret, deleted.Revision)).Status);

        Assert.Equal(SecretRevisionSaveStatus.NotFound, (await Repository.SaveAsync(late.Secret, late.Revision)).Status);
        var successor = ActiveSecret("payments.api");
        Assert.True(await Repository.TryAddAsync(successor));
        Assert.Equal(SecretRevisionSaveStatus.Conflict, (await Repository.SaveAsync(late.Secret, late.Revision)).Status);

        Assert.Equal(successor.Id, (await Repository.FindAsync(TenantId, "payments.api"))!.Id);
    }

    [Fact]
    public async Task A_Delete_That_Is_Refused_Keeps_The_Secret()
    {
        var restored = DeletedSecret();
        Assert.True(await Repository.TryAddAsync(restored));
        restored.Status = SecretStatus.Active;
        Assert.True(await Repository.TryAddAsync(restored));
        var loaded = (await Repository.FindWithRevisionAsync(TenantId, restored.Name))!;
        loaded.Secret.Status = SecretStatus.Deleted;

        // The first deleted copy already has this id.
        Assert.Equal(SecretRevisionSaveStatus.Conflict, (await Repository.SaveAsync(loaded.Secret, loaded.Revision)).Status);

        Assert.Equal(SecretStatus.Active, (await Repository.FindAsync(TenantId, restored.Name))!.Status);
    }

    [Fact]
    public async Task Only_The_First_Of_Two_Writers_That_Loaded_The_Same_Revision_Saves()
    {
        Assert.True(await Repository.TryAddAsync(ActiveSecret("payments.api")));
        var first = (await Repository.FindWithRevisionAsync(TenantId, "payments.api"))!;
        var second = (await Repository.FindWithRevisionAsync(TenantId, "payments.api"))!;
        first.Secret.Description = "first";
        second.Secret.Description = "second";

        var saved = await Repository.SaveAsync(first.Secret, first.Revision);

        Assert.Equal(SecretRevisionSaveStatus.Saved, saved.Status);
        Assert.Equal(SecretRevisionSaveStatus.Conflict, (await Repository.SaveAsync(second.Secret, second.Revision)).Status);
        var stored = (await Repository.FindWithRevisionAsync(TenantId, "payments.api"))!;
        Assert.Equal(("first", saved.Revision), (stored.Secret.Description, stored.Revision));
    }

    [Fact]
    public async Task Changing_A_Loaded_Or_Added_Secret_Changes_Nothing_Stored()
    {
        var added = ActiveSecret("payments.api");
        added.Versions[0].Payload.Metadata["key"] = "stored";
        Assert.True(await Repository.TryAddAsync(added));

        Change(added);
        Change((await Repository.FindAsync(TenantId, "payments.api"))!);
        Change(Assert.Single((await Repository.ListPageAsync(TenantId, new SecretRepositoryListRequest())).Items));

        var stored = (await Repository.FindAsync(TenantId, "payments.api"))!;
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

    [Fact]
    public async Task ListPage_CombinesSearchFacetsScopeStatusAndExclusion()
    {
        await Repository.TryAddAsync(ActiveSecret("payments.alpha", "Payments Alpha", scope: "Finance"));
        await Repository.TryAddAsync(ActiveSecret("payments.configuration", "Payments Config", SecretStoreNames.Configuration, "Finance"));
        await Repository.TryAddAsync(ActiveSecret("payments.other-scope", "Payments Other", scope: "Operations"));
        await Repository.TryAddAsync(ActiveSecret("orders.alpha", "Orders Alpha", scope: "Finance"));
        var deleted = ActiveSecret("payments.deleted", "Payments Deleted", scope: "Finance");
        deleted.Status = SecretStatus.Deleted;
        await Repository.TryAddAsync(deleted);

        var page = await Repository.ListPageAsync(TenantId, new SecretRepositoryListRequest(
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

    [Fact]
    public async Task ListPage_ActiveOnlyUsesAnExplicitBoundaryAndEveryActiveVersion()
    {
        await Repository.TryAddAsync(ActiveSecret("a.non-expiring"));
        await Repository.TryAddAsync(ActiveSecret("b.future", expiresAt: Now.AddMinutes(1)));
        await Repository.TryAddAsync(ActiveSecret("c.at-boundary", expiresAt: Now));
        await Repository.TryAddAsync(ActiveSecret("d.expired", expiresAt: Now.AddMinutes(-1)));
        await Repository.TryAddAsync(ActiveSecret("e.no-versions", versions: []));
        await Repository.TryAddAsync(ActiveSecret(
            "f.retired-version",
            versions: [Version(SecretStatus.Retired)]));
        await Repository.TryAddAsync(ActiveSecret(
            "g.mixed",
            versions:
            [
                Version(expiresAt: Now.AddMinutes(-1)),
                Version(expiresAt: Now.AddMinutes(1), version: 2)
            ]));
        var inactiveRoot = ActiveSecret("h.inactive-root");
        inactiveRoot.Status = SecretStatus.Revoked;
        await Repository.TryAddAsync(inactiveRoot);

        var page = await Repository.ListPageAsync(TenantId, new SecretRepositoryListRequest(
            activeOnly: true,
            now: Now,
            take: 20));

        Assert.Equal(
            ["a.non-expiring", "b.future", "g.mixed"],
            page.Items.Select(secret => secret.Name));
        Assert.Equal(3, page.TotalCount);
    }

    [Fact]
    public async Task ListPage_AppliesCountAndWindowAfterDeterministicOrdering()
    {
        await Repository.TryAddAsync(ActiveSecret("c"));
        await Repository.TryAddAsync(ActiveSecret("a"));
        await Repository.TryAddAsync(ActiveSecret("b"));

        var page = await Repository.ListPageAsync(TenantId, new SecretRepositoryListRequest(skip: 1, take: 1));

        Assert.Equal(3, page.TotalCount);
        Assert.Equal("b", Assert.Single(page.Items).Name);
    }

    [Fact]
    public async Task TryAdd_RejectsNamesOutsideThePortableNormalizedIdentityDomain()
    {
        await Assert.ThrowsAsync<InvalidSecretException>(async () =>
            await Repository.TryAddAsync(ActiveSecret("Payments Api")));
    }

    [Fact]
    public async Task Stored_Casing_Does_Not_Change_Uniqueness_Or_Ordering()
    {
        Assert.True(await Repository.TryAddAsync(ActiveSecret("beta")));
        Assert.True(await Repository.TryAddAsync(ActiveSecret("Alpha")));
        Assert.False(await Repository.TryAddAsync(ActiveSecret("ALPHA")));
        var otherTenant = ActiveSecret("ALPHA");
        otherTenant.TenantId = TenantId.ToUpperInvariant();
        Assert.True(await Repository.TryAddAsync(otherTenant));
        Assert.Equal("Alpha", (await Repository.FindAsync(TenantId, "alpha"))!.Name);
        Assert.Equal("ALPHA", (await Repository.FindAsync(otherTenant.TenantId, "alpha"))!.Name);
        Assert.Equal(new[] { "Alpha", "beta" }, (await Repository.ListPageAsync(TenantId, new SecretRepositoryListRequest())).Items.Select(secret => secret.Name));
    }

    private static Secret DeletedSecret()
    {
        var secret = ActiveSecret("payments.api");
        secret.Status = SecretStatus.Deleted;
        return secret;
    }

    protected static Secret ActiveSecret(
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
