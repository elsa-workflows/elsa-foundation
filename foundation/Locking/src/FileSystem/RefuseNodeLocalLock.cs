using CShells.Lifecycle;
using Elsa.Cluster.Core.Contracts;
using Elsa.Cluster.Core.Models;
using Elsa.Locking.Core;
using Microsoft.Extensions.Configuration;

namespace Elsa.Locking.FileSystem;

/// <summary>
/// Refuses the start of a shell that keeps its locks in the unconfigured, node-local default folder while other hosts can
/// share its data (#2192): there every node would take the same lock in a folder of its own, and each would believe it held
/// it alone. Other hosts can share the data when the host is a member of a cluster, or when its database is a server.
/// </summary>
/// <remarks>
/// A folder the host configured is trusted to be one every node shares, even one equal to the default, because setting a
/// shared path is one of the remedies this refusal names. It runs when the shell starts rather than when the feature registers
/// its services, because only then is known which lock provider the shell ends up with.
/// </remarks>
internal sealed class RefuseNodeLocalLock(
    IDistributedLockProvider provider,
    IEnumerable<ClusterMembershipProviderRegistration> memberships,
    IConfiguration? configuration = null) : IShellInitializer
{
    /// <summary>Ahead of the database work of the same phase, which already takes locks.</summary>
    public const int PrepareOrder = -950;

    /// <summary>EfHostProvider.ConfigurationKey: the engine that every module uses unless it names its own.</summary>
    private const string DatabaseProviderKey = "Elsa:Persistence:EntityFramework:Provider";

    public Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (provider is DistributedLockProviderAdaptor && SharedBy() is { } sharedBy)
            throw new InvalidOperationException(
                $"FileSystemDistributedLocking keeps its locks in '{FileSystemLockingFeature.DefaultLocksFolderPath}', the default folder under this " +
                $"process's working directory, but {sharedBy}. A lock in a node-local folder excludes only the processes that share it, so every node " +
                "would take the same lock at once. Add DatabaseDistributedLocking with its Provider (PostgreSql, SqlServer or MySql), which then takes " +
                $"over, or set FileSystemDistributedLocking:{nameof(FileSystemLockingFeature.LocksFolderPath)} to a folder every node shares.");
        return Task.CompletedTask;
    }

    private string? SharedBy()
    {
        if (memberships.FirstOrDefault(membership => membership.Kind == ClusterProviderKind.Durable) is { } durable)
            return $"this host is a member of a cluster through the durable membership provider '{durable.Name}'";
        if (configuration is null)
            return null;
        // Or the database that the host's default persistence resource names.
        string[] keys = [DatabaseProviderKey, $"Elsa:Persistence:Resources:{configuration["Elsa:Persistence:DefaultResource"]}:Provider"];
        return keys
            .Select(key => (Key: key, Database: configuration[key]?.Trim()))
            .Where(setting => !string.IsNullOrEmpty(setting.Database) && !setting.Database.Equals("Sqlite", StringComparison.OrdinalIgnoreCase))
            .Select(setting => $"{setting.Key} is {setting.Database}, a database that other hosts can share")
            .FirstOrDefault();
    }
}
