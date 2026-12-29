using System.Globalization;
using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;
using Npgsql;

namespace Elsa.Endurance.Checks;

/// <summary>Measures what has to stay flat: the memory, threads, files and connections of each host, and the size of each table.</summary>
internal sealed class ResourceMonitor(ElsaCluster cluster, PostgresServer postgres, OrderBook orders, EnduranceSettings settings, Findings findings) : IDisposable
{
    // Elsa keeps a small row of every deleted run in these tables for a week, so in a shorter run they only grow.
    private static readonly string[] KeepRowsForAWeek =
        ["elsa_engine_actor", "elsa_engine_root", "elsa_engine_schedule_lineage", "elsa_runtime_schedule_occurrence"];

    private readonly DateTimeOffset _startedAt = DateTimeOffset.UtcNow;
    private readonly StreamWriter _file = Create(Path.Combine(settings.Output, "resources.csv"));

    /// <summary>The measurements by name, such as <c>host-a memory (MB)</c>.</summary>
    public SortedDictionary<string, Series> All { get; } = new(StringComparer.Ordinal);

    public async Task MeasureAsync(CancellationToken cancellationToken)
    {
        foreach (var host in cluster.Hosts) await MeasureHostAsync(host);
        foreach (var database in postgres.Databases) await MeasureDatabaseAsync(database, cancellationToken);
        Add("open orders", orders.Open.Count, slack: 100);
    }

    /// <summary>
    /// Compares the second quarter of the run with the last one. Growth in the first quarter is normal: caches fill, and nothing is
    /// old enough to delete.
    /// </summary>
    public void FindGrowth()
    {
        if (DateTimeOffset.UtcNow - _startedAt < settings.Retention * 4) return;

        // Only the first host lives through the whole run, and in a run with an upgrade no host does.
        foreach (var (name, series) in All.Where(series => !series.Key.StartsWith("host-") || series.Key.StartsWith(cluster.Hosts[0].Name) && settings.UpgradeTo is null))
        {
            var quarter = series.Values.Count / 4;
            var before = Median(series.Values.Skip(quarter).Take(quarter));
            var after = Median(series.Values.TakeLast(quarter));
            if (after > before * 1.25 + series.Slack) findings.Add("growth", name, $"Grew from {before:N0} to {after:N0}.");
        }
    }

    public static double Median(IEnumerable<double> values) => values.Order().ToArray() is { Length: > 0 } sorted ? sorted[sorted.Length / 2] : 0;

    public void Dispose() => _file.Dispose();

    private async Task MeasureHostAsync(ElsaHost host)
    {
        if (await host.MeasureAsync() is not [var memory, var threads, var files]) return;
        Add($"{host.Name} memory (MB)", memory / 1024, slack: 100);
        Add($"{host.Name} threads", threads, slack: 20);
        Add($"{host.Name} open files", files, slack: 50);
    }

    private async Task MeasureDatabaseAsync(NpgsqlDataSource database, CancellationToken cancellationToken)
    {
        var connections = await database.ReadAsync("""
            SELECT left(application_name, 6), datname, count(*) FROM pg_stat_activity
            WHERE application_name LIKE 'host-%' AND datname = current_database() GROUP BY 1, 2
            """, row => (Host: row.GetString(0), Database: row.GetString(1), Count: row.GetInt64(2)), cancellationToken);
        foreach (var (host, name, count) in connections ?? []) Add($"{host} connections to {name}", count, slack: 15);

        var tables = await database.ReadAsync("""
            SELECT relname, pg_total_relation_size(relid) / 1024.0 / 1024.0 FROM pg_stat_user_tables
            """, row => (Name: row.GetString(0), Size: row.GetDouble(1)), cancellationToken);
        foreach (var (name, size) in tables ?? []) Add($"{name} (MB)", size, slack: KeepRowsForAWeek.Contains(name) ? double.PositiveInfinity : 20);
    }

    private void Add(string name, double value, double slack)
    {
        if (!All.TryGetValue(name, out var series)) All[name] = series = new Series(slack);
        series.Values.Add(value);
        _file.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{DateTimeOffset.UtcNow:O},{name},{value:0.##}"));
    }

    private static StreamWriter Create(string path)
    {
        var file = new StreamWriter(path) { AutoFlush = true };
        file.WriteLine("time,name,value");
        return file;
    }

    /// <param name="Slack">The growth that means nothing, because it is small for this kind of measurement.</param>
    internal sealed record Series(double Slack)
    {
        public List<double> Values { get; } = [];
    }
}
