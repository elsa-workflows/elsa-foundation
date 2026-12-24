using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal static string RenderSqliteOutcomePrefixes(string sql) => PostgresOutcomePrefix.Replace(sql,
        static match => $"{match.Groups["column"].Value}{match.Groups["negation"].Value} GLOB '{{{match.Groups["prefix"].Value}*'");

    // Only literal outcome prefixes appear in the shared predicates. GLOB keeps their PostgreSQL case sensitivity.
    private static readonly Regex PostgresOutcomePrefix = new(
        """(?<column>(?:[A-Za-z_][A-Za-z0-9_]*\.)?"Entries")(?<negation> NOT)? LIKE '\{\{(?<prefix>[^'%]*)%'""", RegexOptions.CultureInvariant);
}
