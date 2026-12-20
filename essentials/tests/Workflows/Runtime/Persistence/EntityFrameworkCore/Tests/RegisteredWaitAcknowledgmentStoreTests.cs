using Elsa.Persistence.Core.Contracts;
using Elsa.Persistence.Core.Models;
using Elsa.Persistence.EntityFramework;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

public sealed class RegisteredWaitAcknowledgmentStoreTests
{
    [Fact]
    public async Task Acknowledgments_are_stamped_and_unreadable_markers_cannot_confirm_or_release_a_wait()
    {
        await using var connection = new SqliteConnection("Data Source=:memory:");
        await connection.OpenAsync();
        var options = new DbContextOptionsBuilder<RuntimeSqliteDbContext>()
            .UseSqlite(connection, sql => sql.MigrationsHistoryTable(RuntimeEfModule.HistoryTableName)).Options;
        await using var context = new RuntimeSqliteDbContext(options);
        Assert.False(context.Database.HasPendingModelChanges());
        var predecessor = context.Database.GetMigrations().Reverse().Skip(1).First();
        await context.GetService<IMigrator>().MigrateAsync(predecessor);
        await context.Database.MigrateAsync();

        const string tenant = "tenant";
        const string run = "run-incarnation";
        const string wait = "w2";
        const string delivery = "event";
        var receipts = new Dictionary<string, string>(StringComparer.Ordinal) { [wait] = delivery };
        var store = new EfRegisteredWaitAcknowledgments(context, new Accessor(new(tenant)));
        await store.AcknowledgeAsync(tenant, run, wait, delivery, CancellationToken.None);
        var marker = await context.RegisteredWaitAcknowledgments.AsNoTracking().SingleAsync();
        Assert.Equal(RuntimeRegisteredWaitAcknowledgmentEfModule.SchemaVersion, marker.SchemaVersion);
        Assert.Equal(wait, Assert.Single(await store.FindAcknowledgedAsync(tenant, run, receipts, CancellationToken.None)));
        Assert.Equal(marker.Id, Assert.Single(await store.ReadPageAsync(tenant, "", 16, CancellationToken.None)).Id);

        await context.RegisteredWaitAcknowledgments.ExecuteUpdateAsync(update => update.SetProperty(row => row.SchemaVersion, "2.0.0"));
        await Assert.ThrowsAsync<EfSchemaVersionSkewException>(() => store.FindAcknowledgedAsync(tenant, run, receipts, CancellationToken.None));
        await Assert.ThrowsAsync<EfSchemaVersionSkewException>(() => store.ReadPageAsync(tenant, "", 16, CancellationToken.None));
        await Assert.ThrowsAsync<EfSchemaVersionSkewException>(() => store.AcknowledgeAsync(tenant, run, wait, delivery, CancellationToken.None));
        await store.RemoveRetiredMarkersAsync(tenant, run, [marker.Id], CancellationToken.None);
        Assert.Equal("2.0.0", await context.RegisteredWaitAcknowledgments.Select(row => row.SchemaVersion).SingleAsync());

        await context.RegisteredWaitAcknowledgments.ExecuteUpdateAsync(update =>
            update.SetProperty(row => row.SchemaVersion, RuntimeRegisteredWaitAcknowledgmentEfModule.SchemaVersion));
        await store.RemoveRetiredMarkersAsync(tenant, run, [marker.Id], CancellationToken.None);
        Assert.False(await context.RegisteredWaitAcknowledgments.AnyAsync());
    }

    private sealed class Accessor(PersistenceScope scope) : IPersistenceAccessContextAccessor
    {
        public PersistenceAccessContext Current => PersistenceAccessContext.Scoped(scope);
    }
}
