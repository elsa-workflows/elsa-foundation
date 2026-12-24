using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore;
using Elsa.ActorFoundation.BuiltIn.Store.Schema.EntityFrameworkCore.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Elsa.ActorFoundation.Store.Schema.Tests;

/// <summary>Rules that a trigger used to enforce and that the EF model now holds.</summary>
public sealed class SchemaRuleTests
{
    [Fact]
    public async Task A_run_keeps_the_revision_it_was_admitted_at()
    {
        await using var context = new ActorFoundationSqliteDbContext(
            new DbContextOptionsBuilder<ActorFoundationSqliteDbContext>().UseSqlite("Data Source=:memory:").Options);
        var birth = context.Attach(new RootBirthEntity { Reference = "run", Tenant = "tenant", Actor = "0/run", Creator = "creator", Fingerprint = "f", FirstRevision = 1 }).Entity;

        birth.FirstRevision = 2;

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => context.SaveChangesAsync());
        Assert.Contains(nameof(RootBirthEntity.FirstRevision), error.Message, StringComparison.Ordinal);
    }
}
