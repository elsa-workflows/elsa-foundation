using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Entities;
using Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Tests;

public sealed class StandaloneTriggerSchemaWidthTests
{
    [Fact]
    public void The_model_holds_the_actual_resource_and_association_order_keys()
    {
        var width = new[] { "a", new string('x', 128) }.Select(EfRuntimeOperationalStoreSupport.Order).Max(key => key.Length);
        using var context = new RuntimeSqliteDbContext(new DbContextOptionsBuilder<RuntimeSqliteDbContext>()
            .UseSqlite("Data Source=:memory:").Options);
        Assert.True(context.Model.FindEntityType(typeof(StandaloneTriggerEntity))!.FindProperty("TriggerOrderKey")!.GetMaxLength() >= width);
        Assert.True(context.Model.FindEntityType(typeof(TriggerSubscriptionEntity))!.FindProperty("SubscriptionOrderKey")!.GetMaxLength() >= width);
    }
}
