using Elsa.Persistence.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Xunit;

namespace Elsa.Persistence.EntityFramework.Tests;

public sealed class EfMigrationPreconditionTests
{
    [Fact]
    public async Task AutoMigrate_asks_the_context_before_it_sends_a_statement()
    {
        await using var database = new TemporarySqliteDatabase("ef-precondition");
        var commands = new CommandCaptureInterceptor();
        await using var context = Open(database, commands);
        context.Refusal = "Use another database.";

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => EfDatabaseMigrator.ApplyAsync(context, EfProviderNames.Sqlite));

        Assert.Equal(context.Refusal, refused.Message);
        Assert.Empty(commands.Commands);

        context.Refusal = null;
        await EfDatabaseMigrator.ApplyAsync(context, EfProviderNames.Sqlite);

        Assert.Equal(["20260101000000_Guarded"], await context.Database.GetAppliedMigrationsAsync());
    }

    [Fact]
    public async Task Validate_keeps_the_pending_batch_and_explains_why_it_cannot_be_applied()
    {
        await using var database = new TemporarySqliteDatabase("ef-precondition");
        await using var context = Open(database, new CommandCaptureInterceptor());
        context.Refusal = "Use another database.";

        var failure = await Assert.ThrowsAsync<EfPendingMigrationsException>(() =>
            EfDatabaseMigrator.ApplyAsync(context, EfProviderNames.Sqlite, EfMigratePolicy.Validate));

        Assert.Contains(context.Refusal, failure.Message, StringComparison.Ordinal);
        Assert.Equal(["20260101000000_Guarded"], failure.PendingMigrations);
        Assert.Null(failure.Command);
        Assert.DoesNotContain("persistence apply", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validate_does_not_convert_an_unexpected_failure_to_pending_guidance()
    {
        await using var database = new TemporarySqliteDatabase("ef-precondition");
        await using var context = Open(database, new CommandCaptureInterceptor());
        context.Error = new InvalidOperationException("Cannot read the store.");

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            EfDatabaseMigrator.ApplyAsync(context, EfProviderNames.Sqlite, EfMigratePolicy.Validate));

        Assert.Same(context.Error, failure);
    }

    private static GuardedContext Open(TemporarySqliteDatabase database, CommandCaptureInterceptor commands) => new(new DbContextOptionsBuilder<GuardedContext>()
        .UseSqlite(database.ConnectionString, sqlite => sqlite.MigrationsAssembly(typeof(GuardedContext).Assembly.GetName().Name))
        .AddInterceptors(commands).Options);

    internal sealed class GuardedContext(DbContextOptions<GuardedContext> options) : DbContext(options), IEfMigrationPrecondition
    {
        public string? Refusal { get; set; }
        public Exception? Error { get; set; }

        public Task<string?> GetMigrationRefusalAsync(CancellationToken cancellationToken = default) =>
            Error is null ? Task.FromResult(Refusal) : Task.FromException<string?>(Error);
    }

    [DbContext(typeof(GuardedContext)), Migration("20260101000000_Guarded")]
    public sealed class GuardedMigration : Migration
    {
        protected override void Up(MigrationBuilder migrationBuilder) =>
            migrationBuilder.CreateTable("Guarded", table => new { Id = table.Column<int>() }, constraints: table => table.PrimaryKey("PK_Guarded", row => row.Id));
    }
}
