using System.Globalization;
using Elsa.Endurance.Cluster;
using Elsa.Endurance.Orders;

namespace Elsa.Endurance.Checks;

/// <summary>Measures what has to stay flat: the memory, threads, files and connections of each host, and the size of each table.</summary>
internal sealed class ResourceMonitor(ElsaCluster cluster, OrderBook orders, EngineDatabase database, EnduranceSettings settings, Findings findings) : IDisposable
{
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(15);

    // Below this a table or a host is too small for its growth to mean anything.
    private const double Slack = 100;

    private readonly StreamWriter _file = Create(Path.Combine(settings.Output, "resources.csv"));

    /// <summary>The measurements by name, such as <c>host-a memory (MB)</c>.</summary>
    public SortedDictionary<string, List<double>> Series { get; } = new(StringComparer.Ordinal);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            foreach (var host in cluster.Hosts) await MeasureHostAsync(host);
            await MeasureDatabaseAsync(cancellationToken);
            Add("open orders", orders.Open.Count);
            await Task.Delay(Interval, cancellationToken);
        }
    }

    /// <summary>
    /// Compares the second quarter of the run with the last one. Growth in the first quarter is normal: caches fill, and nothing is
    /// old enough to delete.
    /// </summary>
    public void FindGrowth()
    {
        if (settings.Duration < settings.Retention * 4) return;

        // Only the first host lives through the whole run.
        foreach (var (name, values) in Series.Where(series => series.Key.StartsWith(cluster.Hosts[0].Name) || !series.Key.StartsWith("host-")))
        {
            var quarter = values.Count / 4;
            var before = Median(values.Skip(quarter).Take(quarter));
            var after = Median(values.TakeLast(quarter));
            if (after > before * 1.25 + Slack) findings.Add("growth", name, $"Grew from {before:N0} to {after:N0}.");
        }
    }

    public static double Median(IEnumerable<double> values) => values.Order().ToArray() is { Length: > 0 } sorted ? sorted[sorted.Length / 2] : 0;

    public void Dispose() => _file.Dispose();

    private async Task MeasureHostAsync(ElsaHost host)
    {
        if (host.HasFailed) findings.Add("host ended by itself", host.Name, "Nobody stopped it. Its log says why.");
        if (await host.MeasureAsync() is not [var memory, var threads, var files]) return;
        Add($"{host.Name} memory (MB)", memory / 1024);
        Add($"{host.Name} threads", threads);
        Add($"{host.Name} open files", files);
    }

    private async Task MeasureDatabaseAsync(CancellationToken cancellationToken)
    {
        var connections = await database.ReadAsync("""
            SELECT left(application_name, 6), count(*) FROM pg_stat_activity WHERE application_name LIKE 'host-%' GROUP BY 1
            """, row => (Host: row.GetString(0), Count: row.GetInt64(1)), cancellationToken);
        foreach (var (host, count) in connections ?? []) Add($"{host} connections", count);

        var tables = await database.ReadAsync("""
            SELECT relname, pg_total_relation_size(relid) / 1024.0 / 1024.0 FROM pg_stat_user_tables WHERE relname LIKE 'elsa_engine_%'
            """, row => (Name: row.GetString(0), Size: row.GetDouble(1)), cancellationToken);
        foreach (var (name, size) in tables ?? []) Add($"{name} (MB)", size);
    }

    private void Add(string name, double value)
    {
        if (!Series.TryGetValue(name, out var values)) Series[name] = values = [];
        values.Add(value);
        _file.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{DateTimeOffset.UtcNow:O},{name},{value:0.##}"));
    }

    private static StreamWriter Create(string path)
    {
        var file = new StreamWriter(path) { AutoFlush = true };
        file.WriteLine("time,name,value");
        return file;
    }
}
