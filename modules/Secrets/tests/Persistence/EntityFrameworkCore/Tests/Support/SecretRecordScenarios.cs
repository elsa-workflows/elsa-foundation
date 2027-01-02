using Elsa.Secrets.Core.Persistence;
using Xunit;
using static Elsa.Secrets.Persistence.EntityFrameworkCore.Tests.Support.StoredSecrets;

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.Tests.Support;

internal static class SecretRecordScenarios
{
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

    public static async Task FindByLongScopeAsync(ISecretRecordStore store)
    {
        var scope = new string('s', 100) + "München";
        Assert.True(await store.TryAddAsync(Secret("tenant-a", "long.lookup", "long", scope: scope)));
        var page = await store.ListPageAsync("tenant-a", new SecretRecordStoreListRequest(scope: scope.ToUpperInvariant()));
        Assert.Equal("long.lookup", Assert.Single(page.Items).Name);
    }
}
