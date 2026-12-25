using Elsa.Secrets.Core.Persistence;
using Elsa.Secrets.Tests;
using Xunit;

namespace Elsa.Secrets.Persistence.EntityFrameworkCore.Tests;

public sealed class SqliteEfSecretRepositoryContractTests : SecretRepositoryContractTests, IAsyncLifetime
{
    private SqliteEfSecretRepositoryTests.SqliteFixture _fixture = null!;

    protected override ISecretRepository Repository => _fixture.Repository;

    public async Task InitializeAsync() => _fixture = await SqliteEfSecretRepositoryTests.SqliteFixture.CreateAsync();

    public async Task DisposeAsync() => await _fixture.DisposeAsync();
}
