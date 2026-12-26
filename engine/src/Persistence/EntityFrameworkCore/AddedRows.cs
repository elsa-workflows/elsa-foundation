using System.Data.Common;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>
/// Saves the rows that a context has added with one INSERT per table. <c>SaveChanges</c> sends one per row, and on a busy host the number of
/// statements limits how many workflows it can start.
/// </summary>
internal static class AddedRows
{
    /// <summary>Fails with the driver's <see cref="DbException"/>, also for a key that exists already.</summary>
    internal static Task SaveAsync(EngineDb db, EngineDbContext engine, CancellationToken token)
    {
        var dialect = PgCommitDialect.For(EngineDialect.For(db).Engine, db.Database.IsNpgsql());
        var command = new OwnedCommand(dialect, db.Model);
        foreach (var table in engine.ChangeTracker.Entries().GroupBy(row => row.Metadata))
        {
            SetColumn[] columns = [.. table.Key.GetProperties().Select(property => new SetColumn(property.GetColumnName(), property))];
            object?[][] rows = [.. table.Select(row => columns.Select(column => row.CurrentValues[column.Column]).ToArray())];
            command.Statement($"""
                INSERT INTO "{table.Key.GetTableName()}" ({string.Join(", ", columns.Select(column => $"\"{column.Name}\""))})
                SELECT {string.Join(", ", columns.Select(column => column.Ref("s")))} FROM {dialect.Set(command, "s", columns, rows)}
                """);
        }
        var (relational, parameters) = command.Build(db);
        return relational.ExecuteNonQueryAsync(parameters, token);
    }
}
