using System.Data.Common;
using System.Text.RegularExpressions;

namespace Elsa.ActorFoundation.Store.Schema.Tests;

/// <summary>
/// Reads a database's tables back from its own catalog, as one line per column, index, foreign key and check. Names that
/// a database invents are left out, so two schemas are equal when they hold the same data under the same rules.
/// </summary>
internal static partial class SchemaDescription
{
    public static async Task<IReadOnlySet<string>> OfPostgreSqlAsync(DbConnection connection) => await LinesAsync(connection, """
        SELECT 'table ' || c.relname FROM pg_class c WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r'
        UNION ALL
        SELECT 'column ' || c.relname || '.' || a.attname || ' ' || format_type(a.atttypid, a.atttypmod)
            || CASE WHEN a.attnotnull THEN ' not null' ELSE '' END
            || CASE WHEN a.attidentity <> '' OR pg_get_expr(d.adbin, d.adrelid) LIKE 'nextval(%' THEN ' numbered'
                    WHEN d.adbin IS NOT NULL THEN ' default ' || pg_get_expr(d.adbin, d.adrelid) ELSE '' END
        FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid LEFT JOIN pg_attrdef d ON d.adrelid = a.attrelid AND d.adnum = a.attnum
        WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r' AND a.attnum > 0 AND NOT a.attisdropped
        UNION ALL
        SELECT CASE WHEN x.indisunique THEN 'unique ' ELSE 'index ' END || c.relname || ' '
            || regexp_replace(replace(pg_get_indexdef(x.indexrelid), ' COLLATE "C"', ''), '^.* USING ', '')
        FROM pg_index x JOIN pg_class c ON c.oid = x.indrelid WHERE c.relnamespace = 'public'::regnamespace
        UNION ALL
        SELECT CASE k.contype WHEN 'f' THEN 'reference ' ELSE 'check ' END || c.relname || ' ' || pg_get_constraintdef(k.oid)
        FROM pg_constraint k JOIN pg_class c ON c.oid = k.conrelid WHERE k.connamespace = 'public'::regnamespace AND k.contype IN ('c', 'f')
        """, line => Parentheses().Replace(line.Replace("(\"Done\" = false)", "(NOT \"Done\")"), ""));

    /// <summary>The columns of text that a language's rules would order, where the engine expects the order of their bytes.</summary>
    public static async Task<IReadOnlySet<string>> LanguageOrderedAsync(DbConnection connection) => await LinesAsync(connection, """
        SELECT c.relname || '.' || a.attname FROM pg_attribute a JOIN pg_class c ON c.oid = a.attrelid JOIN pg_collation l ON l.oid = a.attcollation
        WHERE c.relnamespace = 'public'::regnamespace AND c.relkind = 'r' AND a.attnum > 0 AND l.collname <> 'C' AND c.relname NOT LIKE '\_\_%'
        """, line => line);

    public static async Task<IReadOnlySet<string>> OfSqliteAsync(DbConnection connection) => await LinesAsync(connection, """
        WITH t AS (SELECT name FROM sqlite_schema WHERE type = 'table' AND name NOT LIKE 'sqlite\_%' ESCAPE '\')
        SELECT 'table ' || name FROM t
        UNION ALL
        SELECT 'column ' || t.name || '.' || c.name || ' ' || upper(c.type) || iif(c."notnull" OR c.pk, ' not null', '')
            || coalesce(' default ' || nullif(trim(c.dflt_value, '()'), ''), '')
        FROM t, pragma_table_xinfo(t.name) c
        UNION ALL
        SELECT iif(i."unique", 'unique ', 'index ') || t.name || ' '
            || (SELECT group_concat(k.name || iif(k."desc", ' DESC', ''), ', ') FROM pragma_index_xinfo(i.name) k WHERE k.key)
            || coalesce((SELECT ' ' || substr(s.sql, instr(upper(s.sql), 'WHERE')) FROM sqlite_schema s WHERE s.name = i.name AND i.partial), '')
        FROM t, pragma_index_list(t.name) i
        UNION ALL
        SELECT 'reference ' || t.name || ' ' || f."table" || ' ' || f.on_delete || ' ' || group_concat(f."from" || '=' || f."to", ', ')
        FROM t, pragma_foreign_key_list(t.name) f GROUP BY t.name, f.id
        """, line => Space().Replace(line, " ").Replace("\"Done\" = 0", "NOT \"Done\"").Trim());

    private static async Task<IReadOnlySet<string>> LinesAsync(DbConnection connection, string sql, Func<string, string> normalize)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync();
        var lines = new SortedSet<string>(StringComparer.Ordinal);
        while (await reader.ReadAsync()) lines.Add(normalize(reader.GetString(0)));
        return lines;
    }

    [GeneratedRegex(@"[()]")]
    private static partial Regex Parentheses();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();
}
