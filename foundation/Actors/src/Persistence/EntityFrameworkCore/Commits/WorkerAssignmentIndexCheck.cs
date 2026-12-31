using System.Text.RegularExpressions;
using Elsa.Actors.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

/// <summary>The check that a store has the indexes of the worker assignments that the engine relies on.</summary>
internal static class WorkerAssignmentIndexCheck
{
    /// <summary>
    /// Refuses a store in which an index of the worker assignments is not as the EF model has it, which the migrations come from. One of
    /// them is what refuses a second job in a slot.
    /// </summary>
    internal static async Task RequireInstalledAsync(ActorDb db, CancellationToken token)
    {
        var dialect = EngineDialect.For(db);
        await using var engine = dialect.Open(db);
        var table = engine.GetService<IDesignTimeModel>().Model.FindEntityType(typeof(WorkerAssignmentEntity))!;
        var installed = (await db.Database.SqlQueryRaw<EngineDialect.InstalledIndex>(dialect.WorkerAssignmentIndexes).ToListAsync(token))
            .Select(index => index with { Columns = WithoutQuotes(index.Columns) }).ToHashSet();
        foreach (var index in table.GetIndexes())
        {
            var columns = string.Join(", ", index.Properties.Select(property => property.GetColumnName()));
            var where = index.GetFilter() is { } filter ? " WHERE " + WithoutQuotes(filter) : "";
            // The host stops on this, so it names the index and says how to continue.
            if (!installed.Contains(new(index.GetDatabaseName()!, columns + where, index.IsUnique)))
                throw new StoreFormatException(
                    $"The worker index {index.GetDatabaseName()} is missing or differs from this build. Create it again as this build's engine migration defines it, then restart.");
        }
    }

    // Each database puts its own quotes and parentheses around names and conditions.
    private static string WithoutQuotes(string sql) => Regex.Replace(sql, """["\[\]()]""", "");
}
