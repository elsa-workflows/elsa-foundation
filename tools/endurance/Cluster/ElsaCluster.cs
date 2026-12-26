namespace Elsa.Endurance.Cluster;

/// <summary>The hosts that share one PostgreSQL server.</summary>
internal sealed class ElsaCluster : IAsyncDisposable
{
    public ElsaCluster(EnduranceSettings settings, PostgresServer postgres)
    {
        var configuration = new HostConfiguration(settings);
        Hosts = [.. Enumerable.Range(0, settings.Hosts).Select(index => new ElsaHost($"host-{(char)('a' + index)}", settings, configuration, postgres))];
        Client = new ElsaClient(Hosts);
    }

    public IReadOnlyList<ElsaHost> Hosts { get; }
    public ElsaClient Client { get; }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        // The first host creates the tables.
        await Hosts[0].StartAsync(cancellationToken);
        await Task.WhenAll(Hosts.Skip(1).Select(host => host.StartAsync(cancellationToken)));
        await Client.LoginAsync(cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        foreach (var host in Hosts) await host.DisposeAsync();
    }
}
