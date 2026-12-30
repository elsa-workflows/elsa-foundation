using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Tests;
using Xunit;

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.Tests;

public sealed class SqliteEfSecretRecordStoreContractTests : SecretRecordStoreContractTests, IAsyncLifetime
{
    private SqliteEfSecretRecordStoreTests.SqliteFixture _fixture = null!;

    protected override ISecretRecordStore RecordStore => _fixture.RecordStore;

    public async Task InitializeAsync() => _fixture = await SqliteEfSecretRecordStoreTests.SqliteFixture.CreateAsync();

    public async Task DisposeAsync() => await _fixture.DisposeAsync();
}
