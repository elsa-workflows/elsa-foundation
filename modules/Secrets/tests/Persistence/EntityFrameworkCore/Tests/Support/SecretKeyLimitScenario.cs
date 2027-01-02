using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Persistence.EntityFrameworkCore.Stores;
using Elsa.Secrets.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Xunit;
using static Elsa.Secrets.Persistence.EntityFrameworkCore.Tests.Support.StoredSecrets;

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.Tests.Support;

internal static class SecretKeyLimitScenario
{
    private static readonly string LongestName = new('a', SecretKeyLimit.NameLength);

    public static async Task CreateAndDeleteAtLimitAsync(SecretsDbContext context)
    {
        var store = new EfSecretRecordStore(context);
        var secret = Secret(SecretKeyLimit.TenantId, LongestName, "value");
        SecretKeyLimit.AssertFillsKey(secret.Name, secret.Id);
        Assert.True(await store.TryAddAsync(secret));

        var loaded = await store.FindWithRevisionAsync(SecretKeyLimit.TenantId, LongestName);
        Assert.NotNull(loaded);
        loaded.Secret.Status = SecretStatus.Deleted;
        var result = await store.SaveAsync(loaded.Secret, loaded.Revision);
        Assert.Equal(SecretRevisionSaveStatus.Saved, result.Status);

        var deleted = await context.Secrets.AsNoTracking().SingleAsync();
        Assert.Equal(SecretKeyLimit.TenantId, deleted.TenantId);
        Assert.Equal(LongestName, deleted.NormalizedName);
        Assert.Equal(secret.Id, deleted.Tombstone);
    }

    public static Secret OneCharacterOverLimit() => Secret(SecretKeyLimit.TenantId, LongestName + "a", "value");
}
