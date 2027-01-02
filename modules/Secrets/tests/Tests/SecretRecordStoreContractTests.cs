using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Management;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Elsa.Secrets.Tests.Support;
using Xunit;

namespace Elsa.Secrets.Tests;

/// <summary>What every <see cref="ISecretRecordStore"/> has to do; a test class per implementation runs it.</summary>
public abstract class SecretRecordStoreContractTests
{
    protected const string TenantId = "tenant-a";
    private static readonly DateTimeOffset Now = new(2026, 7, 18, 12, 0, 0, TimeSpan.Zero);
    private static readonly CancellationToken CancelledToken = new(canceled: true);

    protected abstract ISecretRecordStore RecordStore { get; }

    [Fact]
    public async Task A_cancelled_lookup_does_not_return_the_secret()
    {
        var secret = ActiveSecret("payments.api");
        Assert.True(await RecordStore.TryAddAsync(secret));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            RecordStore.FindWithRevisionAsync(TenantId, secret.Name, CancelledToken).AsTask());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            RecordStore.FindAsync(TenantId, secret.Name, CancelledToken).AsTask());
    }

    [Fact]
    public async Task A_cancelled_add_leaves_the_secret_name_available()
    {
        var secret = ActiveSecret("payments.api");

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            RecordStore.TryAddAsync(secret, CancelledToken).AsTask());

        Assert.True(await RecordStore.TryAddAsync(secret));
    }

    [Fact]
    public async Task A_cancelled_save_keeps_the_active_secret_and_its_revision()
    {
        var secret = ActiveSecret("payments.api");
        Assert.True(await RecordStore.TryAddAsync(secret));
        var loaded = (await RecordStore.FindWithRevisionAsync(TenantId, secret.Name))!;
        loaded.Secret.Status = SecretStatus.Deleted;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            RecordStore.SaveAsync(loaded.Secret, loaded.Revision, CancelledToken).AsTask());

        var stored = (await RecordStore.FindWithRevisionAsync(TenantId, secret.Name))!;
        Assert.Equal(loaded.Revision, stored.Revision);
        Assert.Equal(SecretStatus.Active, stored.Secret.Status);
    }

    [Theory]
    [InlineData(SecretStatus.Active)]
    [InlineData(SecretStatus.Deleted)]
    public async Task A_revision_cannot_be_used_to_save_a_different_identity(SecretStatus status)
    {
        var original = ActiveSecret("payments.api");
        var replacement = ActiveSecret(original.Name);
        replacement.Status = status;

        await AssertIdentityChangeRejectedAsync(original, replacement);
    }

    [Theory]
    [InlineData(null, "owner", SecretStatus.Active)]
    [InlineData("owner", null, SecretStatus.Active)]
    [InlineData("owner", "OWNER", SecretStatus.Active)]
    [InlineData("owner", "other", SecretStatus.Deleted)]
    public async Task Saving_with_the_current_revision_cannot_change_the_owner(string? ownerId, string? attemptedOwnerId, SecretStatus status)
    {
        var original = ActiveSecret("payments.api", ownerId: ownerId);
        var replacement = ActiveSecret(original.Name, id: original.Id, ownerId: attemptedOwnerId);
        replacement.Status = status;

        await AssertIdentityChangeRejectedAsync(original, replacement);
    }

    private async Task AssertIdentityChangeRejectedAsync(Secret original, Secret replacement)
    {
        var saved = await RecordStore.SaveAsync(original, null);
        Assert.Equal(SecretRevisionSaveStatus.Saved, saved.Status);
        Assert.NotNull(saved.Revision);

        var result = await RecordStore.SaveAsync(replacement, saved.Revision);

        Assert.Equal(SecretRevisionSaveStatus.Conflict, result.Status);
        var stored = await RecordStore.FindWithRevisionAsync(TenantId, original.Name);
        Assert.NotNull(stored);
        Assert.Equal(original.Id, stored.Secret.Id);
        Assert.Equal(original.OwnerId, stored.Secret.OwnerId);
        Assert.Equal(saved.Revision, stored.Revision);
        Assert.Equal(SecretStatus.Active, stored.Secret.Status);
    }

    [Theory]
    [InlineData(SecretStatus.Active)]
    [InlineData(SecretStatus.Deleted)]
    public async Task Adding_an_id_too_long_for_a_tombstone_leaves_no_record(SecretStatus status)
    {
        var secret = ActiveSecret("payments.api", id: new string('x', SecretNameConstraints.MaximumIdLength + 1));
        secret.Status = status;

        await Assert.ThrowsAsync<ArgumentException>(() => RecordStore.TryAddAsync(secret).AsTask());
        await Assert.ThrowsAsync<ArgumentException>(() => RecordStore.SaveAsync(secret, null).AsTask());

        Assert.Null(await RecordStore.FindAsync(TenantId, secret.Name));
    }

    [Theory]
    [InlineData(' ', 1)]
    [InlineData('x', SecretNameConstraints.MaximumIdLength + 1)]
    public async Task Saving_an_invalid_id_leaves_the_original_record_intact(char character, int length)
    {
        var original = ActiveSecret("payments.api");
        Assert.True(await RecordStore.TryAddAsync(original));
        var stored = await RecordStore.FindWithRevisionAsync(TenantId, original.Name);
        Assert.NotNull(stored);
        var invalid = ActiveSecret(original.Name, id: new string(character, length));

        await Assert.ThrowsAsync<ArgumentException>(() => RecordStore.SaveAsync(invalid, stored.Revision).AsTask());

        var unchanged = await RecordStore.FindWithRevisionAsync(TenantId, original.Name);
        Assert.NotNull(unchanged);
        Assert.Equal((original.Id, stored.Revision), (unchanged.Secret.Id, unchanged.Revision));
    }

    [Fact]
    public async Task Find_Returns_Deleted_Tombstone()
    {
        var secret = DeletedSecret();

        await RecordStore.TryAddAsync(secret);

        Assert.Equal(SecretStatus.Deleted, (await RecordStore.FindAsync(TenantId, secret.Name))!.Status);
    }

    [Fact]
    public async Task List_Includes_Deleted_Tombstones()
    {
        var secret = DeletedSecret();

        await RecordStore.TryAddAsync(secret);

        Assert.Equal(
            SecretStatus.Deleted,
            Assert.Single((await RecordStore.ListPageAsync(TenantId, new SecretRecordStoreListRequest())).Items).Status);
    }

    [Fact]
    public async Task TryAdd_Accepts_A_Name_Only_A_Deleted_Secret_Holds()
    {
        var deleted = DeletedSecret();
        await RecordStore.TryAddAsync(deleted);
        var successor = ActiveSecret(deleted.Name);

        Assert.True(await RecordStore.TryAddAsync(successor));

        Assert.Equal(successor.Id, (await RecordStore.FindAsync(TenantId, deleted.Name))!.Id);
        var stored = (await RecordStore.ListPageAsync(TenantId, new SecretRecordStoreListRequest())).Items;
        Assert.Equal(new[] { deleted.Id, successor.Id }.Order(), stored.Select(secret => secret.Id).Order());
    }

    [Fact]
    public async Task TryAdd_Refuses_A_Name_A_Revoked_Secret_Holds()
    {
        var revoked = ActiveSecret("payments.api");
        revoked.Status = SecretStatus.Revoked;
        await RecordStore.TryAddAsync(revoked);

        Assert.False(await RecordStore.TryAddAsync(ActiveSecret(revoked.Name)));

        Assert.Equal(revoked.Id, (await RecordStore.FindAsync(TenantId, revoked.Name))!.Id);
    }

    [Fact]
    public async Task Find_Returns_A_Deleted_Secret_Only_While_No_Secret_Holds_The_Name()
    {
        var first = DeletedSecret();
        await RecordStore.TryAddAsync(first);
        var second = ActiveSecret(first.Name, id: new string('x', SecretNameConstraints.MaximumIdLength));
        Assert.True(await RecordStore.TryAddAsync(second));

        Assert.Equal(SecretStatus.Active, (await RecordStore.FindAsync(TenantId, first.Name))!.Status);

        var holder = (await RecordStore.FindWithRevisionAsync(TenantId, first.Name))!;
        holder.Secret.Status = SecretStatus.Deleted;
        Assert.Equal(SecretRevisionSaveStatus.Saved, (await RecordStore.SaveAsync(holder.Secret, holder.Revision)).Status);

        Assert.Equal(SecretStatus.Deleted, (await RecordStore.FindAsync(TenantId, first.Name))!.Status);
        var deleted = await RecordStore.ListPageAsync(TenantId, new SecretRecordStoreListRequest(status: SecretStatus.Deleted));
        Assert.Equal(new[] { first.Id, second.Id }.Order(), deleted.Items.Select(secret => secret.Id).Order());
    }

    [Fact]
    public async Task A_Writer_That_Loaded_A_Secret_Before_It_Was_Deleted_Cannot_Save_Over_What_Followed()
    {
        Assert.True(await RecordStore.TryAddAsync(ActiveSecret("payments.api")));
        var late = (await RecordStore.FindWithRevisionAsync(TenantId, "payments.api"))!;
        var deleted = (await RecordStore.FindWithRevisionAsync(TenantId, "payments.api"))!;
        deleted.Secret.Status = SecretStatus.Deleted;
        Assert.Equal(SecretRevisionSaveStatus.Saved, (await RecordStore.SaveAsync(deleted.Secret, deleted.Revision)).Status);

        Assert.Equal(SecretRevisionSaveStatus.NotFound, (await RecordStore.SaveAsync(late.Secret, late.Revision)).Status);
        var successor = ActiveSecret("payments.api");
        Assert.True(await RecordStore.TryAddAsync(successor));
        Assert.Equal(SecretRevisionSaveStatus.Conflict, (await RecordStore.SaveAsync(late.Secret, late.Revision)).Status);

        Assert.Equal(successor.Id, (await RecordStore.FindAsync(TenantId, "payments.api"))!.Id);
    }

    [Fact]
    public async Task A_Delete_That_Is_Refused_Keeps_The_Secret()
    {
        var restored = DeletedSecret();
        Assert.True(await RecordStore.TryAddAsync(restored));
        restored.Status = SecretStatus.Active;
        Assert.True(await RecordStore.TryAddAsync(restored));
        var loaded = (await RecordStore.FindWithRevisionAsync(TenantId, restored.Name))!;
        loaded.Secret.Status = SecretStatus.Deleted;

        // The first deleted copy already has this id.
        Assert.Equal(SecretRevisionSaveStatus.Conflict, (await RecordStore.SaveAsync(loaded.Secret, loaded.Revision)).Status);

        Assert.Equal(SecretStatus.Active, (await RecordStore.FindAsync(TenantId, restored.Name))!.Status);
    }

    [Fact]
    public async Task Only_The_First_Of_Two_Writers_That_Loaded_The_Same_Revision_Saves()
    {
        Assert.True(await RecordStore.TryAddAsync(ActiveSecret("payments.api")));
        var first = (await RecordStore.FindWithRevisionAsync(TenantId, "payments.api"))!;
        var second = (await RecordStore.FindWithRevisionAsync(TenantId, "payments.api"))!;
        first.Secret.Description = "first";
        second.Secret.Description = "second";

        var saved = await RecordStore.SaveAsync(first.Secret, first.Revision);

        Assert.Equal(SecretRevisionSaveStatus.Saved, saved.Status);
        Assert.Equal(SecretRevisionSaveStatus.Conflict, (await RecordStore.SaveAsync(second.Secret, second.Revision)).Status);
        var stored = (await RecordStore.FindWithRevisionAsync(TenantId, "payments.api"))!;
        Assert.Equal(("first", saved.Revision), (stored.Secret.Description, stored.Revision));
    }

    [Fact]
    public async Task Changing_A_Loaded_Or_Added_Secret_Changes_Nothing_Stored()
    {
        var added = ActiveSecret("payments.api");
        added.Versions[0].Payload.Metadata["key"] = "stored";
        Assert.True(await RecordStore.TryAddAsync(added));

        Change(added);
        Change((await RecordStore.FindAsync(TenantId, "payments.api"))!);
        Change(Assert.Single((await RecordStore.ListPageAsync(TenantId, new SecretRecordStoreListRequest())).Items));

        var stored = (await RecordStore.FindAsync(TenantId, "payments.api"))!;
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
        await RecordStore.TryAddAsync(ActiveSecret("payments.alpha", "Payments Alpha", scope: "Finance"));
        await RecordStore.TryAddAsync(ActiveSecret("payments.configuration", "Payments Config", SecretStoreNames.Configuration, "Finance"));
        await RecordStore.TryAddAsync(ActiveSecret("payments.other-scope", "Payments Other", scope: "Operations"));
        await RecordStore.TryAddAsync(ActiveSecret("orders.alpha", "Orders Alpha", scope: "Finance"));
        var deleted = ActiveSecret("payments.deleted", "Payments Deleted", scope: "Finance");
        deleted.Status = SecretStatus.Deleted;
        await RecordStore.TryAddAsync(deleted);

        var page = await RecordStore.ListPageAsync(TenantId, new SecretRecordStoreListRequest(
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
        await RecordStore.TryAddAsync(ActiveSecret("a.non-expiring"));
        await RecordStore.TryAddAsync(ActiveSecret("b.future", expiresAt: Now.AddMinutes(1)));
        await RecordStore.TryAddAsync(ActiveSecret("c.at-boundary", expiresAt: Now));
        await RecordStore.TryAddAsync(ActiveSecret("d.expired", expiresAt: Now.AddMinutes(-1)));
        await RecordStore.TryAddAsync(ActiveSecret("e.no-versions", versions: []));
        await RecordStore.TryAddAsync(ActiveSecret(
            "f.retired-version",
            versions: [Version(SecretStatus.Retired)]));
        await RecordStore.TryAddAsync(ActiveSecret(
            "g.mixed",
            versions:
            [
                Version(expiresAt: Now.AddMinutes(-1)),
                Version(expiresAt: Now.AddMinutes(1), version: 2)
            ]));
        var inactiveRoot = ActiveSecret("h.inactive-root");
        inactiveRoot.Status = SecretStatus.Revoked;
        await RecordStore.TryAddAsync(inactiveRoot);

        var page = await RecordStore.ListPageAsync(TenantId, new SecretRecordStoreListRequest(
            activeOnly: true,
            now: Now,
            take: 20));

        Assert.Equal(
            ["a.non-expiring", "b.future", "g.mixed"],
            page.Items.Select(secret => secret.Name));
        Assert.Equal(3, page.TotalCount);
    }

    [Fact]
    public async Task Name_filters_apply_before_the_count_and_the_page_window()
    {
        foreach (var name in new[] { "mail.a", "mail.b", "mail.c", "mail.d", "other" })
            await RecordStore.TryAddAsync(ActiveSecret(name));

        var otherTenant = ActiveSecret("mail.b");
        otherTenant.TenantId = "tenant-b";
        await RecordStore.TryAddAsync(otherTenant);

        var names = new List<string> { "MAIL.B", "mail.b", "mail.d", "other" };
        var allowed = SecretNameFilter.Only(names);
        names.Clear();
        foreach (var filter in new[] { allowed, SecretNameFilter.Except(["MAIL.A", "mail.c"]) })
        {
            var page = await RecordStore.ListPageAsync(TenantId,
                new SecretRecordStoreListRequest(search: "mail", skip: 1, take: 1, names: filter));
            Assert.Equal(2, page.TotalCount);
            Assert.Equal("mail.d", Assert.Single(page.Items).Name);
        }
    }

    [Fact]
    public async Task An_empty_selection_matches_no_names()
    {
        await RecordStore.TryAddAsync(ActiveSecret("mail"));
        var page = await RecordStore.ListPageAsync(TenantId, new SecretRecordStoreListRequest(names: SecretNameFilter.Only([])));

        Assert.Empty(page.Items);
        Assert.Equal(0, page.TotalCount);
    }

    [Fact]
    public async Task ListPage_AppliesCountAndWindowAfterDeterministicOrdering()
    {
        await RecordStore.TryAddAsync(ActiveSecret("c"));
        await RecordStore.TryAddAsync(ActiveSecret("a"));
        await RecordStore.TryAddAsync(ActiveSecret("b"));

        var page = await RecordStore.ListPageAsync(TenantId, new SecretRecordStoreListRequest(skip: 1, take: 1));

        Assert.Equal(3, page.TotalCount);
        Assert.Equal("b", Assert.Single(page.Items).Name);
    }

    [Fact]
    public async Task TryAdd_RejectsNamesOutsideThePortableNormalizedIdentityDomain()
    {
        await Assert.ThrowsAsync<InvalidSecretException>(async () =>
            await RecordStore.TryAddAsync(ActiveSecret("Payments Api")));
    }

    [Fact]
    public async Task Stored_Casing_Does_Not_Change_Uniqueness_Or_Ordering()
    {
        Assert.True(await RecordStore.TryAddAsync(ActiveSecret("beta")));
        Assert.True(await RecordStore.TryAddAsync(ActiveSecret("Alpha")));
        Assert.False(await RecordStore.TryAddAsync(ActiveSecret("ALPHA")));
        var otherTenant = ActiveSecret("ALPHA");
        otherTenant.TenantId = TenantId.ToUpperInvariant();
        Assert.True(await RecordStore.TryAddAsync(otherTenant));
        Assert.Equal("Alpha", (await RecordStore.FindAsync(TenantId, "alpha"))!.Name);
        Assert.Equal("ALPHA", (await RecordStore.FindAsync(otherTenant.TenantId, "alpha"))!.Name);
        Assert.Equal(new[] { "Alpha", "beta" }, (await RecordStore.ListPageAsync(TenantId, new SecretRecordStoreListRequest())).Items.Select(secret => secret.Name));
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
        IList<SecretVersion>? versions = null,
        string? id = null,
        string? ownerId = null) => new()
    {
        Id = id ?? SecretTestIds.Next(),
        OwnerId = ownerId,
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
