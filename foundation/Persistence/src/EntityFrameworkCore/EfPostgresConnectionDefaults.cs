using System.Data.Common;

namespace Elsa.Persistence.EntityFrameworkCore;

/// <summary>
/// The Npgsql settings a PostgreSQL connection of the Elsa stores uses unless its connection string sets them (#6350):
/// prepared statements, so the hot statements of a workflow are planned once per connection, a warm pool, and no JIT
/// compilation. Every first-party EF module and the PostgreSQL engine apply the same defaults to the same string, so
/// they share one pool, and the Runtime store and the engine still see one connection string. A setting the connection
/// string names, under any spelling, is left as it is; <c>Max Auto Prepare=0</c> turns prepared statements off, and
/// <c>Options=</c> sends no server options. Neither are server options added where the process sets <c>PGOPTIONS</c>,
/// which Npgsql sends when the connection string has none.
/// </summary>
public static class EfPostgresConnectionDefaults
{
    /// <summary>How many distinct statements a connection keeps prepared.</summary>
    public const int MaxAutoPrepare = 256;

    /// <summary>How often a statement runs on a connection before it is prepared.</summary>
    public const int AutoPrepareMinUsages = 2;

    /// <summary>How many connections the pool keeps open while idle.</summary>
    public const int MinimumPoolSize = 4;

    /// <summary>
    /// The server options of each connection: JIT compilation off. The stores' statements are short, and PostgreSQL decides
    /// to compile one from its estimated cost, then compiles it again on every run: an engine poll over a large inbox took
    /// 150 to 360 ms to compile and under 1 ms to run (#6485).
    /// </summary>
    public const string ServerOptions = "-c jit=off";

    private static readonly (string Keyword, string[] Spellings, string Value)[] Defaults =
    [
        ("Max Auto Prepare", ["maxautoprepare"], MaxAutoPrepare.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ("Auto Prepare Min Usages", ["autoprepareminusages"], AutoPrepareMinUsages.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ("Minimum Pool Size", ["minimumpoolsize", "minpoolsize"], MinimumPoolSize.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ("Options", ["options"], ServerOptions)
    ];

    /// <summary>
    /// <paramref name="connectionString"/> with each default it does not set appended. A string that already sets every
    /// one is returned unchanged, so applying the defaults twice gives the same string.
    /// </summary>
    public static string Apply(string connectionString) => Apply(connectionString, Environment.GetEnvironmentVariable("PGOPTIONS"));

    /// <summary>
    /// <paramref name="connectionString"/> with its defaults, given the process's <c>PGOPTIONS</c>: an <c>Options</c> added
    /// to the string would take its place, so where it is set the server options are left to it.
    /// </summary>
    internal static string Apply(string connectionString, string? environmentOptions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        var named = builder.Keys.Cast<string>().Select(Normalize).ToHashSet(StringComparer.Ordinal);
        var missing = Defaults.Where(setting => !setting.Spellings.Any(named.Contains)).ToArray();
        if (!string.IsNullOrWhiteSpace(environmentOptions))
            missing = missing.Where(setting => setting.Keyword != "Options").ToArray();
        // A string that sets its pool maximum, under any spelling, sizes its own pool: a minimum added beside it could exceed
        // the maximum, which Npgsql refuses, and the parsed builder no longer tells which of repeated assignments wins.
        if (named.Contains("maximumpoolsize") || named.Contains("maxpoolsize"))
            missing = missing.Where(setting => setting.Keyword != "Minimum Pool Size").ToArray();
        if (missing.Length == 0) return connectionString;
        var suffix = string.Concat(missing.Select(setting => $"{setting.Keyword}={setting.Value};"));
        return connectionString.TrimEnd().EndsWith(';') ? connectionString.TrimEnd() + suffix : connectionString.TrimEnd() + ";" + suffix;
    }

    private static string Normalize(string keyword) =>
        new(keyword.Where(character => !char.IsWhiteSpace(character)).Select(char.ToLowerInvariant).ToArray());
}
