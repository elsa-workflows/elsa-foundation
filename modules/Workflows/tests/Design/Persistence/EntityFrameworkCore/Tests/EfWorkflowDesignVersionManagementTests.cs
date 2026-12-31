using Elsa.Persistence.EntityFrameworkCore.Tests;
using Elsa.Workflows.Design.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Elsa.Workflows.Design.Persistence.EntityFrameworkCore.Tests;

/// <summary>The SQLite leg of the version scenarios that the native provider tests run on the other providers.</summary>
public sealed class EfWorkflowDesignVersionManagementTests : IAsyncDisposable
{
    private readonly TemporarySqliteDatabase _database = new("workflows-design-versions");

    [Fact]
    public Task Restoring_a_version_adds_its_content_as_a_new_version() => VersionManagementScenarios.RestoreAsync(CreateContext);

    [Fact]
    public Task Promoting_a_draft_that_equals_the_latest_version_saves_nothing() => VersionManagementScenarios.PromoteAsync(CreateContext);

    [Fact]
    public Task Deleting_a_version_keeps_the_latest_and_what_is_in_use() => VersionManagementScenarios.DeleteAsync(CreateContext);

    private WorkflowsDesignDbContext CreateContext() =>
        new WorkflowsDesignSqliteDbContext(new DbContextOptionsBuilder<WorkflowsDesignSqliteDbContext>().UseSqlite(_database.ConnectionString).Options);

    public ValueTask DisposeAsync() => _database.DisposeAsync();
}
