using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>
/// The checks write their own SQL for PostgreSQL. This rewrites it for the other databases, as far as the checks need it. The store writes
/// its SQL for each database itself, and nothing here changes that.
/// </summary>
internal sealed class ServerSql(bool sqlServer) : DbCommandInterceptor
{
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) => new(Rewrite(command, result));

    public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result) => Rewrite(command, result);

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default) => new(Rewrite(command, result));

    private T Rewrite<T>(DbCommand command, T result)
    {
        var sql = command.CommandText;
        if (sql == "SET LOCAL lock_timeout = '1s'") command.CommandText = sqlServer ? "SET LOCK_TIMEOUT 1000" : "SET innodb_lock_wait_timeout = 1";
        else if (sql.Contains('"'))
        {
            sql = Statistics.Replace(sql, sqlServer ? "UPDATE STATISTICS" : "ANALYZE TABLE");
            command.CommandText = sqlServer ? ToSqlServer(sql) : ToMySql(sql);
        }
        return result;
    }

    private static string ToMySql(string sql)
    {
        // The store itself never writes a table name this way for MySQL.
        if (!sql.Contains("\"elsa_engine_", StringComparison.Ordinal) && !sql.Contains(" AS \"", StringComparison.Ordinal)) return sql;
        sql = Now.Replace(sql, "CAST(UNIX_TIMESTAMP(NOW(3)) * 1000 AS SIGNED)");
        sql = Shared(Regex.Replace(sql, @"\bAS (integer|bigint)\)", "AS SIGNED)"));
        sql = Regex.Replace(sql, @"\bAS text\)", "AS CHAR)");
        sql = Series.Replace(sql, "(WITH RECURSIVE g(n) AS (SELECT $1 UNION ALL SELECT n + 1 FROM g WHERE n < $2) SELECT n AS $3 FROM g) AS $3");
        sql = Regex.Replace(sql, $@"({Operand}) IS (NOT )?DISTINCT FROM ({Operand})", match =>
            $"{(match.Groups[2].Success ? "" : "NOT ")}{match.Groups[1]} <=> {match.Groups[3]}");
        // A range that is held to its end refuses new rows. A connection that the store used before ends after a short idle time.
        sql = Regex.Replace(sql, @"LOCK TABLE ONLY (""\w+"") IN ACCESS EXCLUSIVE MODE",
            "SET SESSION wait_timeout = 60; SELECT COUNT(*) FROM $1 FOR UPDATE");
        if (sql.Contains("RECURSIVE", StringComparison.Ordinal)) sql = "SET SESSION cte_max_recursion_depth = 1000000; " + sql;
        return sql.Replace("FOR NO KEY UPDATE", "FOR UPDATE").Replace('"', '`');
    }

    private static string ToSqlServer(string sql)
    {
        // The store wrote this for SQL Server itself.
        if (Regex.IsMatch(sql, @"\bFROM \[|\bWITH \(|OPENJSON|DATEDIFF_BIG|@@ROWCOUNT|\bOUTPUT\b|^\s*MERGE")) return sql;
        sql = Regex.Replace(sql, @"\bcount\(\*\)(?!::int|\s+AS int)", "COUNT_BIG(*)", RegexOptions.IgnoreCase);
        sql = Shared(Now.Replace(sql, "DATEDIFF_BIG(millisecond, '1970-01-01', SYSUTCDATETIME())"));
        sql = Regex.Replace(sql, @"(FROM ""\w+"")(\s+WHERE [^()]*?)\s+FOR (UPDATE|NO KEY UPDATE|SHARE)( SKIP LOCKED)?", match =>
            $"{match.Groups[1]} WITH ({(match.Groups[3].Value == "SHARE" ? "REPEATABLEREAD" : "XLOCK")}, ROWLOCK{(match.Groups[4].Success ? ", READPAST" : "")}){match.Groups[2]}");
        sql = Series.Replace(sql, "(SELECT value FROM GENERATE_SERIES($1, $2)) AS $3($3)");
        sql = Regex.Replace(sql, @"\bAS text\)", "AS nvarchar(max))");
        sql = Regex.Replace(sql, @"ALTER TABLE ""(\w+)"" RENAME TO ""(\w+)""", "EXEC sp_rename '$1', '$2'");
        sql = Regex.Replace(sql, @"ALTER TABLE ""(\w+)"" RENAME COLUMN ""(\w+)"" TO ""(\w+)""", "EXEC sp_rename '$1.$2', '$3', 'COLUMN'");
        sql = sql.Replace(" ADD COLUMN ", " ADD ");
        sql = Regex.Replace(sql, @"LOCK TABLE ONLY (""\w+"") IN ACCESS EXCLUSIVE MODE", "SELECT COUNT(*) FROM $1 WITH (TABLOCKX, HOLDLOCK)");
        if (Regex.IsMatch(sql, @"INSERT INTO ""elsa_engine_message"" \([^)]*""Seq"""))
            sql = $"SET IDENTITY_INSERT \"elsa_engine_message\" ON; {sql}; SET IDENTITY_INSERT \"elsa_engine_message\" OFF";
        sql = Regex.Replace(sql, @"\bbool_(and|or)\(", "MIN(", RegexOptions.IgnoreCase);
        sql = Regex.Replace(sql, @"(?<!')\btrue\b(?!')", "1", RegexOptions.IgnoreCase);
        sql = Regex.Replace(sql, @"(?<!')\bfalse\b(?!')", "0", RegexOptions.IgnoreCase);
        sql = Regex.Replace(sql, @"\boctet_length\(((?:\w+\.)?""StateWire"")\)", "CAST(DATALENGTH($1) AS int)");
        sql = Regex.Replace(sql, @"\boctet_length\(((?:\w+\.)?""\w+"")\)", "CAST(DATALENGTH(CAST($1 COLLATE Latin1_General_100_CI_AS_SC_UTF8 AS varchar(max))) AS int)");
        sql = Regex.Replace(sql, @"\blength\(", "LEN(");
        sql = Flag.Replace(sql, "$0 = 1");
        for (var end = 0; (end = sql.IndexOf(" AS \"", end, StringComparison.Ordinal)) >= 0; end += 5)
        {
            // A condition is no value.
            var start = StartOfValue(sql, end);
            if (!IsCondition(sql[start..end])) continue;
            var value = $" CAST(CASE WHEN{sql[start..end]} THEN 1 ELSE 0 END AS bit)";
            sql = sql[..start] + value + sql[end..];
            end = start + value.Length;
        }
        return sql;
    }

    private static int StartOfValue(string sql, int end)
    {
        var depth = 0;
        for (var at = end - 1; at > 0; at--)
            if (sql[at] == ')') depth++;
            else if (sql[at] == '(' && depth-- == 0) return at + 1;
            else if (depth == 0 && (sql[at] == ',' || sql[at] is ' ' or '\n' && sql[..at].EndsWith("SELECT", StringComparison.Ordinal))) return at + 1 - (sql[at] == ',' ? 0 : 1);
        return end;
    }

    private static bool IsCondition(string value)
    {
        while (Regex.Replace(value, @"\([^()]*\)", "") is var outer && outer != value) value = outer;
        return Regex.IsMatch(value, @"[=<>]|\b(EXISTS|IS|IN|LIKE|AND|OR|NOT)\b") && !value.Contains("CASE", StringComparison.Ordinal);
    }

    private static readonly Regex Flag = new("""(?<=\b(?:AND|OR|WHERE|ON|NOT|WHEN) |\()(?:\w+\.)?"(?:Done|Retired|Suspended)"(?=\s*(?:$|\)|AND|OR|THEN|GROUP|ORDER))""");

    private static string Shared(string sql)
    {
        // Only PostgreSQL shows which transaction wrote a row, so on the others these checks prove less.
        sql = Regex.Replace(Regex.Replace(sql, @" AND \w+\.xmin = \w+\.xmin", ""), @"\b(\w+\.)?xmin::text", "'any'");
        return Joined.Replace(Cast.Replace(sql, ""), match => $"CONCAT({match.Value.Replace(" || ", ", ")})");
    }

    private const string Operand = """(?:'[^']*'|\w+\([^()]*\)|\([^()]*\)|[\w.@"]+)""";

    private static readonly Regex Statistics = new(@"^ANALYZE\b(?! TABLE)");

    private static readonly Regex Joined = new($@"{Operand}(?: \|\| {Operand})+");

    private static readonly Regex Now = new(@"(?:floor)?\(extract\(epoch from clock_timestamp\(\)\) \* 1000\)(?:::bigint)?");

    private static readonly Regex Series = new(@"generate_series\((\w+), (@?\w+)\)(?: AS)? (\w+)");

    private static readonly Regex Cast = new(@"::(bigint|text|integer|int|jsonb)\b");
}
