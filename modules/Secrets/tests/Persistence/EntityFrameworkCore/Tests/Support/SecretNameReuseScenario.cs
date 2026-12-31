using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Core.Stores;
using Elsa.Secrets.Core.Types;
using Elsa.Secrets.Persistence.EntityFrameworkCore.Stores;
using Elsa.Secrets.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.Tests.Support;

/// <summary>
/// What every provider's migrated schema holds once a soft delete frees a name, deleting the way the manager does,
/// through the revision-aware path: the deleted secret keeps its row and every version beside the new secret that takes
/// the name, a writer still holding the deleted secret's revision cannot save over that successor, and the key itself,
/// not only the record store's check before it inserts, refuses a second row holding the name.
/// </summary>
internal static class SecretNameReuseScenario
{
    private const string TenantId = "tenant-reuse";
    private const string Name = "reused.name";

    /// <param name="context">A context on a database every Secrets migration has been applied to.</param>
    /// <param name="bypass">A second context on the same database, for the write that bypasses the record store.</param>
    public static async Task RunAsync(SecretsDbContext context, SecretsDbContext bypass)
    {
        var recordStore = new EfSecretRecordStore(context);
        var original = Secret("first", "second");
        original.Name = "Reused.Name";
        Assert.True(await recordStore.TryAddAsync(original));
        var loaded = (await recordStore.FindWithRevisionAsync(TenantId, Name))!;
        loaded.Secret.Status = SecretStatus.Deleted;
        Assert.Equal(SecretRevisionSaveStatus.Saved, (await recordStore.SaveAsync(loaded.Secret, loaded.Revision)).Status);

        var successor = Secret("successor");
        successor.Name = "REUSED.name";
        Assert.True(await recordStore.TryAddAsync(successor));
        Assert.False(await recordStore.TryAddAsync(Secret("duplicate")));
        var holder = (await recordStore.FindWithRevisionAsync(TenantId, Name))!;
        Assert.Equal(successor.Id, holder.Secret.Id);
        Assert.Equal("REUSED.name", holder.Secret.Name);
        Assert.Equal("successor", Assert.Single(holder.Secret.Versions).Payload.Value);
        Assert.Equal(SecretRevisionSaveStatus.Conflict, (await recordStore.SaveAsync(loaded.Secret, loaded.Revision)).Status);
        var deleted = Assert.Single((await recordStore.ListPageAsync(
            TenantId,
            new SecretRecordStoreListRequest(status: SecretStatus.Deleted))).Items);
        Assert.Equal(original.Id, deleted.Id);
        Assert.Equal(["first", "second"], deleted.Versions.Select(version => version.Payload.Value));

        await VerifyNameFiltersAsync(recordStore, original, successor);

        bypass.Secrets.Add(SecretRecordMapper.ToRecord(Secret("bypassing-the-record-store")));
        var refused = await Assert.ThrowsAsync<DbUpdateException>(() => bypass.SaveChangesAsync());
        Assert.True(EfRelationalExceptionClassifier.IsUniqueConstraintViolation(refused));
        Assert.Equal(2, await context.Secrets.CountAsync(row => row.TenantId == TenantId && row.NormalizedName == Name));
    }

    private static async Task VerifyNameFiltersAsync(EfSecretRecordStore recordStore, Secret original, Secret successor)
    {
        var other = Secret("unrelated");
        other.Name = "unrelated.name";
        Assert.True(await recordStore.TryAddAsync(other));

        // The last permitted entry must match both generations, regardless of casing.
        var names = Enumerable.Range(1, SecretNameFilter.MaximumNames).Select(index => $"unused.{index}").ToArray();
        names[^1] = "Reused.NAME";
        var included = await recordStore.ListPageAsync(TenantId,
            new SecretRecordStoreListRequest(names: SecretNameFilter.Only(names)));
        Assert.Equal(2, included.TotalCount);
        Assert.Equal([successor.Id, original.Id], included.Items.Select(secret => secret.Id));

        var excluded = await recordStore.ListPageAsync(TenantId,
            new SecretRecordStoreListRequest(names: SecretNameFilter.Except(names)));
        Assert.Equal(1, excluded.TotalCount);
        Assert.Equal(other.Id, Assert.Single(excluded.Items).Id);
    }

    private static Secret Secret(params string[] values) => new()
    {
        Id = SecretTestIds.Next(),
        TenantId = TenantId,
        Name = Name,
        DisplayName = Name,
        TypeName = SecretTypeNames.Text,
        StoreName = SecretStoreNames.Encrypted,
        Versions =
        [
            .. values.Select((value, index) => new SecretVersion
            {
                Version = index + 1,
                Status = SecretStatus.Active,
                Payload = SecretPayload.FromValue(value)
            })
        ]
    };
}
