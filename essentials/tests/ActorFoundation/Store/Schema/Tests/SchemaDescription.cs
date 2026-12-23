using System.Data.Common;
using System.Text.RegularExpressions;

namespace Elsa.ActorFoundation.Store.Schema.Tests;

/// <summary>
/// Reads a database's schema back from its own catalog, as one line per table, column, key, index, foreign key, check, view,
/// sequence and function. Names of keys, indexes and checks are left out, so two schemas are equal when they hold the same
/// data under the same rules.
/// </summary>
internal static partial class SchemaDescription
{
    public static async Task<IReadOnlySet<string>> OfPostgreSqlAsync(DbConnection connection) => await LinesAsync(connection, """
        SELECT 'table ' || c.relname FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r'
        UNION ALL
        SELECT 'column ' || c.relname || '.' || a.attname || ' ' || format_type(a.atttypid, a.atttypmod)
            || CASE WHEN a.attnotnull THEN ' not null' ELSE '' END
            || CASE WHEN a.attidentity = 'a' THEN ' always numbered' WHEN a.attidentity = 'd' OR pg_get_expr(d.adbin, d.adrelid) LIKE 'nextval(%' THEN ' numbered'
                    WHEN d.adbin IS NOT NULL THEN ' default ' || pg_get_expr(d.adbin, d.adrelid) ELSE '' END
        FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
        WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r' AND a.attnum > 0 AND NOT a.attisdropped
        UNION ALL
        SELECT CASE WHEN x.indisprimary THEN 'primary ' WHEN x.indisunique THEN 'unique ' ELSE 'index ' END || c.relname || ' '
            || regexp_replace(replace(pg_get_indexdef(x.indexrelid, 0, true), ' COLLATE "C"', ''), '^.* USING ', '')
        FROM pg_index x JOIN pg_class c ON c.oid = x.indrelid WHERE c.relnamespace = 'public'::regnamespace
        UNION ALL
        SELECT CASE k.contype WHEN 'f' THEN 'reference ' ELSE 'check ' END || c.relname || ' ' || pg_get_constraintdef(k.oid, true)
        FROM pg_constraint k JOIN pg_class c ON c.oid = k.conrelid WHERE k.connamespace = 'public'::regnamespace AND k.contype IN ('c', 'f')
        UNION ALL
        SELECT CASE c.relkind WHEN 'S' THEN 'sequence ' ELSE 'view ' END || c.relname FROM pg_class c
        WHERE c.relnamespace = 'public'::regnamespace AND c.relkind IN ('v', 'm', 'S')
            AND NOT EXISTS (SELECT 1 FROM pg_depend o WHERE o.objid = c.oid AND o.classid = 'pg_class'::regclass AND o.deptype IN ('a', 'i'))
        UNION ALL
        SELECT 'function ' || p.proname FROM pg_proc p WHERE p.pronamespace = 'public'::regnamespace AND p.prorettype <> 'trigger'::regtype
        """, line => line.Replace("\"Done\" = false", "NOT \"Done\"").Replace("CHECK (\"Singleton\")", "CHECK (\"Singleton\" = true)"));

    /// <summary>The columns of text that a language's rules would order, where the engine expects the order of their bytes.</summary>
    public static async Task<IReadOnlySet<string>> LanguageOrderedAsync(DbConnection connection) => await LinesAsync(connection, """
        SELECT c.relname || '.' || a.attname FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_collation l ON l.oid = a.attcollation
        WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r' AND a.attnum > 0 AND l.collname <> 'C' AND c.relname NOT LIKE '\_\_%'
        """, line => line);

    public static async Task<IReadOnlySet<string>> OfSqliteAsync(DbConnection connection) => await LinesAsync(connection, """
        -- Only a STRICT or WITHOUT ROWID table refuses a null in its key by itself.
        WITH t AS (SELECT name, strict OR wr AS full_key FROM pragma_table_list WHERE schema = 'main' AND type = 'table' AND name NOT LIKE 'sqlite\_%' ESCAPE '\')
        SELECT 'table ' || name FROM t
        UNION ALL
        SELECT 'column ' || t.name || '.' || c.name || ' ' || upper(c.type) || iif(c."notnull" OR (c.pk AND t.full_key), ' not null', '')
            || coalesce(' default ' || nullif(trim(c.dflt_value, '()'), ''), '')
        FROM t, pragma_table_xinfo(t.name) c
        UNION ALL
        SELECT 'primary ' || t.name || ' ' || group_concat(c.name, ', ' ORDER BY c.pk) FROM t, pragma_table_xinfo(t.name) c WHERE c.pk GROUP BY t.name
        UNION ALL
        SELECT iif(i."unique", 'unique ', 'index ') || t.name || ' '
            || (SELECT group_concat(k.name || iif(k.coll = 'BINARY', '', ' COLLATE ' || k.coll) || iif(k."desc", ' DESC', ''), ', ') FROM pragma_index_xinfo(i.name) k WHERE k.key)
            || coalesce((SELECT ' ' || substr(s.sql, instr(upper(s.sql), 'WHERE')) FROM sqlite_schema s WHERE s.name = i.name AND i.partial), '')
        FROM t, pragma_index_list(t.name) i WHERE i.origin <> 'pk'
        UNION ALL
        SELECT 'reference ' || t.name || ' ' || f."table" || ' ' || f.on_delete || ' ' || f.on_update || ' ' || group_concat(f."from" || '=' || f."to", ', ')
        FROM t, pragma_foreign_key_list(t.name) f GROUP BY t.name, f.id
        UNION ALL
        SELECT 'view ' || name FROM sqlite_schema WHERE type = 'view'
        UNION ALL
        SELECT 'numbered-once ' || name FROM sqlite_schema WHERE type = 'table' AND upper(sql) LIKE '%AUTOINCREMENT%'
        """, line => Space().Replace(line, " ").Replace("\"Done\" = 0", "NOT \"Done\"").Trim());

    /// <summary>SQLite keeps its checks only as the text that created the table. One line for each, in one spelling.</summary>
    public static async Task<IReadOnlySet<string>> SqliteChecksAsync(DbConnection connection)
    {
        var checks = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var table in await SqliteTablesAsync(connection))
            foreach (Match start in Check().Matches(table.Value))
            {
                var (from, depth, quote) = (start.Index + start.Length, 1, '\0');
                var at = from;
                for (; depth > 0; at++)
                {
                    var character = table.Value[at];
                    if (quote != '\0') quote = character == quote ? '\0' : quote;
                    else if (character is '\'' or '"') quote = character;
                    else if (character == '(') depth++;
                    else if (character == ')') depth--;
                }
                checks.Add($"check {table.Key} " + Space().Replace(table.Value[from..(at - 1)], " ").Trim()
                    .Replace("\"Singleton\" = 1", "\"Singleton\" = true").Replace("\"Done\" = 1", "\"Done\""));
            }
        return checks;
    }

    /// <summary>The tables with text in another order than its bytes.</summary>
    public static async Task<IReadOnlyList<string>> SqliteLanguageOrderedAsync(DbConnection connection) =>
        [.. (await SqliteTablesAsync(connection)).Where(table => OtherOrder().IsMatch(table.Value)).Select(table => table.Key)];

    /// <summary>The number of foreign keys that wait for the commit.</summary>
    public static async Task<int> SqliteDeferredReferencesAsync(DbConnection connection) =>
        (await SqliteTablesAsync(connection)).Sum(table => Deferred().Count(table.Value));

    private static async Task<IReadOnlyDictionary<string, string>> SqliteTablesAsync(DbConnection connection) =>
        (await LinesAsync(connection, "SELECT name || char(10) || sql FROM sqlite_schema WHERE type = 'table' AND sql IS NOT NULL", line => line))
        .Select(line => line.Split('\n', 2)).ToDictionary(parts => parts[0], parts => Comment().Replace(parts[1], ""), StringComparer.Ordinal);

    private static async Task<IReadOnlySet<string>> LinesAsync(DbConnection connection, string sql, Func<string, string> normalize)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var lines = new SortedSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync()) lines.Add(normalize(reader.GetString(0)));
        return lines;
    }

    [GeneratedRegex(@"\bCHECK\s*\(", RegexOptions.IgnoreCase)]
    private static partial Regex Check();

    [GeneratedRegex(@"\bDEFERRABLE\s+INITIALLY\s+DEFERRED\b", RegexOptions.IgnoreCase)]
    private static partial Regex Deferred();

    [GeneratedRegex(@"\bCOLLATE\s+(?!""?BINARY\b)", RegexOptions.IgnoreCase)]
    private static partial Regex OtherOrder();

    [GeneratedRegex(@"--[^\n]*")]
    private static partial Regex Comment();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();
}
