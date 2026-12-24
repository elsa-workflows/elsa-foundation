using Elsa.Workflows.Design.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.ProviderTests;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Elsa.Workflows.Dashboard.Persistence.EntityFrameworkCore.ProviderTests;

[Collection(RuntimeBookmarksPostgreSqlFixture.CollectionName)]
public sealed class EfWorkflowPortfolioDataSourcePostgreSqlSmokeTests(RuntimeBookmarksPostgreSqlFixture fixture)
{
    [SkippableFact]
    public Task PostgreSql_portfolio_design_and_runtime_query_smoke() =>
        WorkflowPortfolioProviderSmoke.RunAsync(fixture,
            connection => new WorkflowsDesignPostgreSqlDbContext(
                new DbContextOptionsBuilder<WorkflowsDesignPostgreSqlDbContext>().UseNpgsql(connection).Options),
            connection => new RuntimePostgreSqlDbContext(
                new DbContextOptionsBuilder<RuntimePostgreSqlDbContext>().UseNpgsql(connection).Options),
            RuntimePostgreSqlDbContext.ExpectedProviderName);
}

[Collection(RuntimeBookmarksSqlServerFixture.CollectionName)]
public sealed class EfWorkflowPortfolioDataSourceSqlServerSmokeTests(RuntimeBookmarksSqlServerFixture fixture)
{
    [SkippableFact]
    public Task SqlServer_portfolio_design_and_runtime_query_smoke() =>
        WorkflowPortfolioProviderSmoke.RunAsync(fixture,
            connection => new WorkflowsDesignSqlServerDbContext(
                new DbContextOptionsBuilder<WorkflowsDesignSqlServerDbContext>().UseSqlServer(connection).Options),
            connection => new RuntimeSqlServerDbContext(
                new DbContextOptionsBuilder<RuntimeSqlServerDbContext>().UseSqlServer(connection).Options),
            RuntimeSqlServerDbContext.ExpectedProviderName);
}

[Collection(RuntimeBookmarksMySqlFixture.CollectionName)]
public sealed class EfWorkflowPortfolioDataSourceMySqlSmokeTests(RuntimeBookmarksMySqlFixture fixture)
{
    [SkippableFact]
    public Task MySql_portfolio_design_and_runtime_query_smoke() =>
        WorkflowPortfolioProviderSmoke.RunAsync(fixture,
            connection => new WorkflowsDesignMySqlDbContext(
                new DbContextOptionsBuilder<WorkflowsDesignMySqlDbContext>().UseMySQL(connection).Options),
            connection => new RuntimeMySqlDbContext(
                new DbContextOptionsBuilder<RuntimeMySqlDbContext>().UseMySQL(connection).Options),
            RuntimeMySqlDbContext.ExpectedProviderName);
}
