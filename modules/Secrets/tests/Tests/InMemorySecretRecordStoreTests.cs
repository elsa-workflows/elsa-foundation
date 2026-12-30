using Elsa.Secrets.Core;
using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Persistence;
using Xunit;

namespace Elsa.Secrets.Tests;

public sealed class InMemorySecretRecordStoreTests : SecretRecordStoreContractTests
{
    protected override ISecretRecordStore RecordStore { get; } = new InMemorySecretRecordStore();

    [Fact]
    public async Task A_Save_That_Throws_Keeps_The_Stored_Secret()
    {
        Assert.True(await RecordStore.TryAddAsync(ActiveSecret("payments.api")));
        var loaded = (await RecordStore.FindWithRevisionAsync(TenantId, "payments.api"))!;
        // Metadata keys ignore case, so these two cannot be copied.
        loaded.Secret.Versions[0].Payload = new SecretPayload
        {
            Metadata = new Dictionary<string, string>(StringComparer.Ordinal) { ["key"] = "1", ["Key"] = "2" }
        };

        await Assert.ThrowsAsync<ArgumentException>(async () => await RecordStore.SaveAsync(loaded.Secret, loaded.Revision));

        Assert.Equal(loaded.Revision, (await RecordStore.FindWithRevisionAsync(TenantId, "payments.api"))!.Revision);
    }
}
