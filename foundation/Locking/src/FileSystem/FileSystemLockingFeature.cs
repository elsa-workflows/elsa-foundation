using CShells.Features;
using CShells.Lifecycle;
using Elsa.Locking.Core;
using Elsa.Specifications.PackageManifest.Generator.Hints;
using Elsa.Locking.FileSystem.Options;
using Medallion.Threading.FileSystem;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace Elsa.Locking.FileSystem;

[ManifestRuntimeKind(ElsaRuntimeKinds.Server)]
[ManifestFeatureCategory("Locking")]
[ManifestFeatureCategory("Infrastructure")]
[ShellFeature(
    name: "FileSystemDistributedLocking",
    DisplayName = "File System Distributed Locking",
    Description = "Provides services to enable distributed locking using the file system"
)]
public class FileSystemLockingFeature : IShellFeature
{
    /// <summary>The folder this feature keeps its locks in unless <see cref="LocksFolderPath"/> names another: node-local.</summary>
    internal static string DefaultLocksFolderPath => Path.Join(Environment.CurrentDirectory, "App_Data", "locks");

    [ManifestSetting(DisplayName = "Locks folder path", Description = "Directory used to store file-system distributed lock files. A lock excludes only the processes that share this folder, so a host on a database server must name a folder every node shares, or add DatabaseDistributedLocking.", Category = "Locking", Required = true)]
    public string LocksFolderPath
    {
        get => _locksFolderPath ?? DefaultLocksFolderPath;
        set => _locksFolderPath = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    // Null until a host names a folder (a blank value names none), so a folder that happens to equal the default still counts as chosen.
    private string? _locksFolderPath;

    [ManifestSetting(DisplayName = "Lock acquisition timeout", Description = "Maximum time in minutes to wait when acquiring a distributed lock.", Category = "Locking", DefaultValue = "10")]

    public double LockAcquisitionTimeoutMinutes { get; set; } = 10;

    public void ConfigureServices(IServiceCollection services)
    {
        services.Configure<DistributedLockingOptions>(options =>
        {
            options.LockAcquisitionTimeout = TimeSpan.FromMinutes(LockAcquisitionTimeoutMinutes);
        });
        // A lock that another feature or the host provides reaches further than this one, whichever registers first.
        services.TryAddSingleton<IDistributedLockProvider>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<DistributedLockingOptions>>();
            var medallionLockProvider = new FileDistributedSynchronizationProvider(new DirectoryInfo(LocksFolderPath));
            return new DistributedLockProviderAdaptor(medallionLockProvider, options);
        });
        if (_locksFolderPath is null)
            services.AddShellInitializer<RefuseNodeLocalLock>(LifecyclePhase.Prepare, RefuseNodeLocalLock.PrepareOrder);
    }
}
