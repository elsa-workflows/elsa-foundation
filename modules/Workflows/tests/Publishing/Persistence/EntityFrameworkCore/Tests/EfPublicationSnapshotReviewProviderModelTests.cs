using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Tests;

public sealed class EfPublicationSnapshotReviewProviderModelTests
{
    [Theory]
    [InlineData("Sqlite", typeof(PublishingSnapshotReviewSqliteDbContext), "INTEGER")]
    [InlineData("SqlServer", typeof(PublishingSnapshotReviewSqlServerDbContext), "bigint")]
    [InlineData("PostgreSql", typeof(PublishingSnapshotReviewPostgreSqlDbContext), "bigint")]
    [InlineData("MySql", typeof(PublishingSnapshotReviewMySqlDbContext), "bigint")]
    public void Provider_contexts_build_the_same_portable_model(string provider, Type contextType, string expiryColumnType)
    {
        using var context = CreateContext(provider);
        Assert.Equal(contextType, context.GetType());
        var entity = context.Model.FindEntityType("Elsa.Workflows.Publishing.Persistence.EntityFrameworkCore.Entities.PublicationSnapshotReviewEntity")!;
        Assert.Equal(PublishingSnapshotReviewEfModule.TableName, entity.GetTableName());
        Assert.Equal(expiryColumnType, entity.FindProperty("ExpiresAt")!.GetColumnType());
        Assert.Equal("PreflightToken", entity.FindPrimaryKey()!.Properties.Single().Name);

        var policy = context.Model.FindEntityType(typeof(PublicationPolicyEntity))!;
        Assert.Equal(PublishingPolicyEfModule.PolicyTableName, policy.GetTableName());
        Assert.Equal(PublishingPolicyEfModule.EncodedPolicyKeyMaximumLength, policy.FindProperty(nameof(PublicationPolicyEntity.PolicyKey))!.GetMaxLength());
        Assert.Equal(PublishingPolicyEfModule.EncodedIdentityMaximumLength, policy.FindProperty(nameof(PublicationPolicyEntity.WorkflowDefinitionId))!.GetMaxLength());
        Assert.Equal(PublishingPolicyEfModule.EncodedIdentityMaximumLength, policy.FindProperty(nameof(PublicationPolicyEntity.DefaultSlotName))!.GetMaxLength());
        Assert.Contains(policy.GetIndexes(), index => index.IsUnique &&
            index.Properties.Select(property => property.Name).SequenceEqual([
                nameof(PublicationPolicyEntity.TenantIdHash),
                nameof(PublicationPolicyEntity.PolicyKeyHash)]));
    }

    [Theory]
    [InlineData("Sqlite")]
    [InlineData("SqlServer")]
    [InlineData("PostgreSql")]
    [InlineData("MySql")]
    public void The_publishing_tables_are_the_ones_its_stores_use(string provider)
    {
        using var context = CreateContext(provider);

        var tables = context.Model.GetEntityTypes()
            .Where(entity => entity.ClrType.Namespace == typeof(PublicationPolicyEntity).Namespace)
            .Select(entity => entity.GetTableName());

        Assert.Equal(
            [
                PublishingLedgerEfModule.ActivityDraftTestRunTableName,
                PublishingLedgerEfModule.ActivityPublicationReceiptTableName,
                PublishingPolicyEfModule.PolicyTableName,
                PublishingLedgerEfModule.PublicationRecordTableName,
                PublishingSnapshotReviewEfModule.TableName
            ],
            tables.Order(StringComparer.Ordinal));
    }

    private static PublishingSnapshotReviewDbContext CreateContext(string provider) => provider switch
    {
        "Sqlite" => new PublishingSnapshotReviewSqliteDbContext(new DbContextOptionsBuilder<PublishingSnapshotReviewSqliteDbContext>().UseSqlite("Data Source=:memory:").Options),
        "SqlServer" => new PublishingSnapshotReviewSqlServerDbContext(new DbContextOptionsBuilder<PublishingSnapshotReviewSqlServerDbContext>().UseSqlServer("Server=unused;Database=unused;User ID=unused;Password=unused").Options),
        "PostgreSql" => new PublishingSnapshotReviewPostgreSqlDbContext(new DbContextOptionsBuilder<PublishingSnapshotReviewPostgreSqlDbContext>().UseNpgsql("Host=unused;Database=unused;Username=unused;Password=unused").Options),
        "MySql" => new PublishingSnapshotReviewMySqlDbContext(new DbContextOptionsBuilder<PublishingSnapshotReviewMySqlDbContext>().UseMySQL("Server=unused;Database=unused;User=unused;Password=unused").Options),
        _ => throw new ArgumentOutOfRangeException(nameof(provider))
    };
}
