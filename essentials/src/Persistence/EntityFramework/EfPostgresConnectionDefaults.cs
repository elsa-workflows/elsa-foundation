using System.Data.Common;

namespace Elsa.Persistence.EntityFramework;

/// <summary>
/// The Npgsql settings a PostgreSQL connection of the Elsa stores uses unless its connection string sets them (#6350):
/// prepared statements, so the hot statements of a workflow are planned once per connection, and a warm pool. Every
/// first-party EF module and the PostgreSQL kernel apply the same defaults to the same string, so they share one pool,
/// and the Runtime store and the kernel still see one connection string. A setting the connection string names, under
/// any spelling, is left as it is; <c>Max Auto Prepare=0</c> turns prepared statements off.
/// </summary>
public static class EfPostgresConnectionDefaults
{
    /// <summary>How many distinct statements a connection keeps prepared.</summary>
    public const int MaxAutoPrepare = 256;

    /// <summary>How often a statement runs on a connection before it is prepared.</summary>
    public const int AutoPrepareMinUsages = 2;

    /// <summary>How many connections the pool keeps open while idle.</summary>
    public const int MinimumPoolSize = 4;

    private static readonly (string Keyword, string[] Spellings, string Value)[] Defaults =
    [
        ("Max Auto Prepare", ["maxautoprepare"], MaxAutoPrepare.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ("Auto Prepare Min Usages", ["autoprepareminusages"], AutoPrepareMinUsages.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        ("Minimum Pool Size", ["minimumpoolsize", "minpoolsize"], MinimumPoolSize.ToString(System.Globalization.CultureInfo.InvariantCulture))
    ];

    /// <summary>
    /// <paramref name="connectionString"/> with each default it does not set appended. A string that already sets every
    /// one is returned unchanged, so applying the defaults twice gives the same string.
    /// </summary>
    public static string Apply(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        var builder = new DbConnectionStringBuilder { ConnectionString = connectionString };
        // Two spellings of one keyword can both appear; the later one wins, as in Npgsql.
        var values = new Dictionary<string, string?>(StringComparer.Ordinal);
        string? maximumText = null;
        foreach (string key in builder.Keys)
        {
            var normalized = Normalize(key);
            values[normalized] = builder[key]?.ToString();
            if (normalized is "maximumpoolsize" or "maxpoolsize") maximumText = values[normalized];
        }
        var missing = Defaults.Where(setting => !setting.Spellings.Any(values.ContainsKey)).ToArray();
        // A string that caps its pool below the default minimum keeps its own minimum: Npgsql refuses a minimum above the maximum.
        if (MaximumPoolSize(maximumText) is < MinimumPoolSize)
            missing = missing.Where(setting => setting.Keyword != "Minimum Pool Size").ToArray();
        if (missing.Length == 0) return connectionString;
        var suffix = string.Concat(missing.Select(setting => $"{setting.Keyword}={setting.Value};"));
        return connectionString.TrimEnd().EndsWith(';') ? connectionString.TrimEnd() + suffix : connectionString.TrimEnd() + ";" + suffix;
    }

    private static int? MaximumPoolSize(string? text) =>
        int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var maximum)
            ? maximum : null;

    private static string Normalize(string keyword) =>
        new(keyword.Where(character => !char.IsWhiteSpace(character)).Select(char.ToLowerInvariant).ToArray());
}
