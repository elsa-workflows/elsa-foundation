using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore;

internal abstract class ActorRowLocks
{
    internal static ActorRowLocks For(DbContext db) => db.Database.ProviderName switch
    {
        "Microsoft.EntityFrameworkCore.Sqlite" => Sqlite.Instance,
        "Microsoft.EntityFrameworkCore.SqlServer" => SqlServer.Instance,
        "Npgsql.EntityFrameworkCore.PostgreSQL" => PostgreSql.Instance,
        "MySql.EntityFrameworkCore" => MySql.Instance,
        _ => throw new NotSupportedException(db.Database.ProviderName)
    };

    /// <summary>The store writes its SQL with "double quotes" around names. This is <paramref name="sql"/> as the database reads it.</summary>
    internal virtual string Sql(string sql) => sql;

    /// <summary>Follows a table in a query that holds its rows of that table until the transaction ends, together with <see cref="ForUpdate"/>.</summary>
    internal virtual string HoldHint => "";

    /// <summary>Ends a query that holds its rows of <paramref name="tables"/>, in that order, until the transaction ends.</summary>
    internal abstract string ForUpdate(params string[] tables);

    /// <summary>The query for the rows of <paramref name="table"/> that <paramref name="where"/> finds, held until the transaction ends.</summary>
    protected abstract string SelectHeld(string table, string where, RowHold hold);

    /// <summary>The first <paramref name="count"/> of those rows by <paramref name="order"/> that no other transaction holds.</summary>
    protected abstract string SelectFree(string table, string where, string order, int count);

    /// <summary>Who else can hold the rows that a query holds.</summary>
    protected enum RowHold
    {
        /// <summary>Nobody.</summary>
        Alone,

        /// <summary>Every transaction that only needs them not to change.</summary>
        Shared
    }

    /// <summary>
    /// The rows of <typeparamref name="T"/> that <paramref name="where"/> finds. They don't change until the transaction ends, and
    /// others can hold them too.
    /// </summary>
    internal IQueryable<T> HoldShared<T>(DbContext context, string where, params object[] values) where T : class =>
        context.Set<T>().FromSqlRaw(Sql(SelectHeld(Table<T>(context), where, RowHold.Shared)), values);

    /// <summary>The rows of <typeparamref name="T"/> that <paramref name="where"/> finds. Nobody else holds or changes them until the transaction ends.</summary>
    internal IQueryable<T> Hold<T>(DbContext context, string where, params object[] values) where T : class =>
        context.Set<T>().FromSqlRaw(Sql(SelectHeld(Table<T>(context), where, RowHold.Alone)), values);

    /// <summary>
    /// The first <paramref name="count"/> rows of <typeparamref name="T"/> by <paramref name="order"/> that <paramref name="where"/> finds and nobody
    /// else holds. Nobody else holds or changes them until the transaction ends.
    /// </summary>
    internal IQueryable<T> HoldFree<T>(DbContext context, string where, string order, int count, params object[] values) where T : class =>
        context.Set<T>().FromSqlRaw(Sql(SelectFree(Table<T>(context), where, order, count)), values);

    private static string Table<T>(DbContext context) => $"\"{context.Model.FindEntityType(typeof(T))!.GetTableName()}\"";

    private sealed class Sqlite : ActorRowLocks
    {
        internal static readonly Sqlite Instance = new();
        internal override string ForUpdate(params string[] tables) => "";
        protected override string SelectHeld(string table, string where, RowHold hold) => $"SELECT * FROM {table} WHERE {where}";
        protected override string SelectFree(string table, string where, string order, int count) =>
            $"SELECT * FROM {table} WHERE {where} ORDER BY \"{order}\" LIMIT {count}";
    }

    private sealed class SqlServer : ActorRowLocks
    {
        internal static readonly SqlServer Instance = new();
        internal override string HoldHint => "WITH (XLOCK, ROWLOCK, FORCESEEK)";
        private const string SharedHoldHint = "WITH (REPEATABLEREAD, ROWLOCK, FORCESEEK)";
        internal override string ForUpdate(params string[] tables) => "OPTION (FORCE ORDER)";
        protected override string SelectHeld(string table, string where, RowHold hold) =>
            $"SELECT * FROM {table} {(hold == RowHold.Shared ? SharedHoldHint : HoldHint)} WHERE {where}";
        protected override string SelectFree(string table, string where, string order, int count) =>
            $"SELECT TOP ({count}) * FROM {table} WITH (XLOCK, ROWLOCK, READPAST) WHERE {where} ORDER BY \"{order}\"";
    }

    private sealed class PostgreSql : ActorRowLocks
    {
        internal static readonly PostgreSql Instance = new();
        internal override string ForUpdate(params string[] tables) => "FOR UPDATE OF " + string.Join(", ", tables);
        protected override string SelectHeld(string table, string where, RowHold hold) =>
            $"SELECT * FROM {table} WHERE {where} {(hold == RowHold.Shared ? "FOR SHARE" : "FOR UPDATE")}";
        protected override string SelectFree(string table, string where, string order, int count) =>
            $"SELECT * FROM {table} WHERE {where} ORDER BY \"{order}\" LIMIT {count} FOR UPDATE SKIP LOCKED";
    }

    private sealed class MySql : ActorRowLocks
    {
        internal static readonly MySql Instance = new();
        internal override string Sql(string sql) => sql.Replace('"', '`');
        internal override string ForUpdate(params string[] tables) => "FOR UPDATE OF " + string.Join(", ", tables);
        protected override string SelectHeld(string table, string where, RowHold hold) =>
            $"SELECT * FROM {table} WHERE {where} {(hold == RowHold.Shared ? "FOR SHARE" : "FOR UPDATE")}";
        protected override string SelectFree(string table, string where, string order, int count) =>
            $"SELECT * FROM {table} WHERE {where} ORDER BY \"{order}\" LIMIT {count} FOR UPDATE SKIP LOCKED";
    }
}
