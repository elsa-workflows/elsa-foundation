using System.Data.Common;

namespace Elsa.Persistence.EntityFrameworkCore;

/// <summary>
/// Puts the host-wide schema on the search path of a PostgreSQL connection. EF qualifies the names in the SQL it writes, but the
/// workflow engine writes its own SQL without a schema, and runs part of it on the Runtime store's connection. Every module gets the
/// same path, whatever schema of its own it has, so that they keep one connection string: they compare it to share a transaction, and
/// the pool depends on it.
/// </summary>
internal static class EfPostgresSearchPath
{
    /// <summary>
    /// <paramref name="connectionString"/> with <paramref name="schema"/> as its whole search path, in place of any path it names.
    /// A second schema behind it could hold another engine store, whose tables would then be found.
    /// </summary>
    public static string Apply(string connectionString, string schema)
    {
        // Quoted, because PostgreSQL reads an unquoted name in lower case and EF quotes it.
        var path = $"\"{schema}\"";
        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        // Npgsql also accepts the keyword without its space. The last assignment wins, so the rest of the string stays as it is.
        string[] keywords = [.. builder.Keys.Cast<string>()
            .Where(key => string.Equals(key.Replace(" ", ""), "SearchPath", StringComparison.OrdinalIgnoreCase)).DefaultIfEmpty("Search Path")];
        return $"{connectionString.TrimEnd().TrimEnd(';')};{string.Concat(keywords.Select(keyword => $"{keyword}='{path}';"))}";
    }
}
