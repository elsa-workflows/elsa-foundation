using System.Data;
using Elsa.Persistence.EntityFramework;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;

namespace Elsa.Workflows.Runtime.Persistence.EntityFrameworkCore.Stores;

internal static class PostgresAdmissionRowLock
{
    internal static Task<TEntity?> ReadAsync<TEntity>(RuntimeDbContext context, string id, CancellationToken token,
        string keyProperty = "Id", bool forUpdate = false) where TEntity : class =>
        Query<TEntity>(context, id, keyProperty, forUpdate).SingleOrDefaultAsync(token);

    internal static IQueryable<TEntity> Query<TEntity>(RuntimeDbContext context, string id,
        string keyProperty = "Id", bool forUpdate = false) where TEntity : class
    {
        if (context.Database.ProviderName != EfProviderNames.PostgreSql || context.Database.CurrentTransaction?.GetDbTransaction().IsolationLevel is not
            (IsolationLevel.ReadCommitted or IsolationLevel.Serializable))
            throw new InvalidOperationException("PostgreSQL admission locks require an owned transaction.");

        var entity = context.Model.FindEntityType(typeof(TEntity)) ?? throw new InvalidOperationException("Missing admission entity mapping.");
        var table = entity.GetTableName() ?? throw new InvalidOperationException("Missing admission table mapping.");
        var schema = entity.GetSchema();
        var store = StoreObjectIdentifier.Table(table, schema);
        var idColumn = entity.FindProperty(keyProperty)?.GetColumnName(store) ?? throw new InvalidOperationException("Missing admission ID mapping.");
        var quote = context.GetService<ISqlGenerationHelper>();
        var sql = "SELECT * FROM " + quote.DelimitIdentifier(table, schema) + " WHERE " + quote.DelimitIdentifier(idColumn) + " = {0}" +
            (forUpdate ? " FOR UPDATE" : " FOR SHARE");
        var rows = context.Set<TEntity>().FromSqlRaw(sql, id);
        return forUpdate ? rows : rows.AsNoTracking();
    }
}
