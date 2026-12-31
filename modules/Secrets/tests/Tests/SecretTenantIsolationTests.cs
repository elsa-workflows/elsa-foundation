using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Tests.Support;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class SecretTenantIsolationTests
{
    public static TheoryData<string, Func<ISecretRecordStore>> RecordStores { get; } = new()
    {
        { "In-memory", () => new InMemorySecretRecordStore() }
    };

    [Theory]
    [MemberData(nameof(RecordStores))]
    public async Task Same_name_is_isolated_by_authoritative_tenant(
        string _,
        Func<ISecretRecordStore> recordStoreFactory)
    {
        var recordStore = recordStoreFactory();
        var alpha = Secret("tenant-alpha", "payments.api", "alpha-value");
        var beta = Secret("tenant-beta", "payments.api", "beta-value");

        Assert.True(await recordStore.TryAddAsync(alpha));
        Assert.True(await recordStore.TryAddAsync(beta));

        var storedAlpha = await recordStore.FindAsync("tenant-alpha", "payments.api");
        Assert.Equal("alpha-value", storedAlpha?.GetLatestActiveVersion(DateTimeOffset.UnixEpoch)?.Payload.Value);
        var storedBeta = await recordStore.FindAsync("tenant-beta", "payments.api");
        Assert.Equal("beta-value", storedBeta?.GetLatestActiveVersion(DateTimeOffset.UnixEpoch)?.Payload.Value);
        Assert.Equal("tenant-alpha", Assert.Single((await recordStore.ListPageAsync("tenant-alpha", new())).Items).TenantId);
        Assert.Equal("tenant-beta", Assert.Single((await recordStore.ListPageAsync("tenant-beta", new())).Items).TenantId);
    }

    [Theory]
    [MemberData(nameof(RecordStores))]
    public async Task Missing_tenant_is_rejected_instead_of_falling_back_to_shared_storage(
        string _,
        Func<ISecretRecordStore> recordStoreFactory)
    {
        var recordStore = recordStoreFactory();
        var unscoped = Secret("", "payments.api", "value");

        await Assert.ThrowsAsync<ArgumentException>(async () => await recordStore.TryAddAsync(unscoped));
        await Assert.ThrowsAsync<ArgumentException>(async () => await recordStore.FindAsync("", "payments.api"));
        await Assert.ThrowsAsync<ArgumentException>(async () => await recordStore.ListPageAsync("", new()));
    }

    private static Secret Secret(string tenantId, string name, string value) => new()
    {
        Id = SecretTestIds.Next(),
        TenantId = tenantId,
        Name = name,
        DisplayName = name,
        Versions =
        [
            new SecretVersion
            {
                Version = 1,
                Payload = SecretPayload.FromValue(value)
            }
        ]
    };
}
