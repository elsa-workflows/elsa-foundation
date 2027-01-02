using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;
using Xunit;
using static Elsa.Secrets.Persistence.EntityFrameworkCore.Tests.Support.StoredSecrets;

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.Tests.Support;

internal static class SecretRecordScenarios
{
    private const string IdentitySecretName = "identity.projection";

    public static async Task<SecretRevisionedRecord> SaveAndRejectStaleRevisionAsync(ISecretRecordStore store)
    {
        const string tenant = "tenant-a";
        const string name = "payments.api";
        Assert.True(await store.TryAddAsync(Secret(tenant, name, "alpha", scope: "Finance")));
        Assert.False(await store.TryAddAsync(Secret(tenant, name, "duplicate")));
        Assert.True(await store.TryAddAsync(Secret("TENANT-A", name, "other-tenant")));

        var original = await store.FindAsync(tenant, name);
        var otherTenant = await store.FindAsync("TENANT-A", name);
        Assert.Equal("alpha", original?.GetLatestActiveVersion(DateTimeOffset.UnixEpoch)?.Payload.Value);
        Assert.Equal("other-tenant", otherTenant?.GetLatestActiveVersion(DateTimeOffset.UnixEpoch)?.Payload.Value);

        var current = await store.FindWithRevisionAsync(tenant, name);
        Assert.NotNull(current);
        Assert.StartsWith("ef:", current.Revision, StringComparison.Ordinal);
        Assert.Equal(name, current.Secret.DisplayName);
        current.Secret.DisplayName = "Payments API";
        var saved = await store.SaveAsync(current.Secret, current.Revision);
        Assert.Equal(SecretRevisionSaveStatus.Saved, saved.Status);
        Assert.NotEqual(current.Revision, saved.Revision);

        current.Secret.DisplayName = "Stale writer";
        var stale = await store.SaveAsync(current.Secret, current.Revision);
        Assert.Equal(SecretRevisionSaveStatus.Conflict, stale.Status);

        var winner = await store.FindWithRevisionAsync(tenant, name);
        Assert.NotNull(winner);
        Assert.Equal(saved.Revision, winner.Revision);
        Assert.Equal("Payments API", winner.Secret.DisplayName);

        Assert.True(await store.TryAddAsync(Secret(tenant, "payments.backup", "backup", scope: "Operations")));
        var page = await store.ListPageAsync(tenant, new SecretRecordStoreListRequest(search: "MENTS.API"));
        var match = Assert.Single(page.Items);
        Assert.Equal(name, match.Name);
        Assert.Equal("Payments API", match.DisplayName);
        return winner;
    }

    public static async Task CheckExpiryAcrossOffsetsAsync(ISecretRecordStore store)
    {
        const string tenant = "expiry";
        var now = new DateTimeOffset(2026, 8, 16, 11, 0, 0, TimeSpan.FromHours(-1));
        // The later instant has the earlier local time. At exactly noon UTC the first secret has expired.
        var atCutoff = now.ToOffset(TimeSpan.FromHours(2));
        var stillActive = now.AddMinutes(1).ToOffset(TimeSpan.FromHours(-2));
        Assert.True(await store.TryAddAsync(Secret(tenant, "offset.now", "at-cutoff", expiresAt: atCutoff)));
        Assert.True(await store.TryAddAsync(Secret(tenant, "offset.future", "future", expiresAt: stillActive)));

        var page = await store.ListPageAsync(tenant, new SecretRecordStoreListRequest(activeOnly: true, now: now));

        Assert.Equal("offset.future", Assert.Single(page.Items).Name);
        Assert.Equal(1, page.TotalCount);
    }

    public static async Task<Secret> CheckLongLookupFiltersAsync(ISecretRecordStore store)
    {
        const string tenant = "tenant-a";
        var typeName = new string('t', 100) + "é";
        var storeName = new string('s', 100) + "München";
        var scope = new string('p', 100) + "Königstraße";
        var secret = Secret(tenant, "long.lookup", "value", storeName: storeName, scope: scope);
        secret.TypeName = typeName;
        Assert.True(await store.TryAddAsync(secret));

        var byScope = await store.ListPageAsync(tenant, new SecretRecordStoreListRequest(scope: scope.ToUpperInvariant()));
        Assert.Equal(secret.Name, Assert.Single(byScope.Items).Name);

        var matches = await FindAsync(typeName.ToUpperInvariant(), storeName.ToUpperInvariant(), scope.ToUpperInvariant());
        Assert.Equal(secret.Name, Assert.Single(matches).Name);

        // Change just one suffix at a time so ignoring any one filter returns the record.
        Assert.Empty(await FindAsync(typeName + "x", storeName, scope));
        Assert.Empty(await FindAsync(typeName, storeName + "x", scope));
        Assert.Empty(await FindAsync(typeName, storeName, scope + "x"));
        return secret;

        async Task<IReadOnlyList<Secret>> FindAsync(string typeName, string storeName, string scope)
        {
            var request = new SecretRecordStoreListRequest(typeName: typeName, storeName: storeName, scope: scope);
            return (await store.ListPageAsync(tenant, request)).Items;
        }
    }

    public static async Task SaveAndFindLongIdentityAsync(ISecretRecordStore store, string tenantId)
    {
        var identity = LongNonAsciiIdentity();
        var secret = Secret(tenantId, IdentitySecretName, "identity-value", "München identity projection",
            storeName: identity.StoreName, scope: identity.Scope);
        secret.TypeName = identity.TypeName;
        Assert.True(await store.TryAddAsync(secret));

        await CheckLongIdentityAsync(store, tenantId);
    }

    public static async Task CheckLongIdentityAsync(ISecretRecordStore store, string tenantId)
    {
        var identity = LongNonAsciiIdentity();
        var page = await store.ListPageAsync(tenantId, new SecretRecordStoreListRequest(
            typeName: identity.TypeName.ToLowerInvariant(),
            storeName: identity.StoreName.ToLowerInvariant(),
            scope: identity.Scope.ToLowerInvariant()));

        var secret = Assert.Single(page.Items);
        Assert.Equal(IdentitySecretName, secret.Name);
        Assert.Equal(identity.TypeName, secret.TypeName);
        Assert.Equal(identity.StoreName, secret.StoreName);
        Assert.Equal(identity.Scope, secret.Scope);
    }

    private static (string TypeName, string StoreName, string Scope) LongNonAsciiIdentity() =>
        ($"Typé-{new string('Ä', 96)}", $"Storé-{new string('Ö', 96)}", $"Scopé-{new string('Ü', 96)}");
}
