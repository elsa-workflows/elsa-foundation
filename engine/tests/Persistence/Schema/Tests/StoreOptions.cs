using Elsa.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.Schema.Tests;

internal static class StoreOptions
{
    /// <summary>The options with which a host opens the engine's store.</summary>
    internal static DbContextOptions<EngineDb> For(string provider, string connectionString)
    {
        var options = new DbContextOptionsBuilder<EngineDb>();
        EfRelationalProviderBinding.Use(options, provider, connectionString, EngineEfModule.HistoryTableName);
        return options.Options;
    }
}
