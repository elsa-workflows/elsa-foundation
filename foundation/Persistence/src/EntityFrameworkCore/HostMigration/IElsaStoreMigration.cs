using Elsa.Hosting;

namespace Elsa.Persistence.EntityFrameworkCore.HostMigration;

/// <summary>
/// One store that <see cref="ElsaMigrationHostExtensions.MigrateElsaAsync"/> migrates. Every EF module gets one from
/// <c>AddEfModuleMigrations</c>; only a store that migrates itself another way registers its own.
/// </summary>
public interface IElsaStoreMigration
{
    /// <summary>
    /// Whether the store belongs to the host container. CShells copies the host's registrations into every shell, so a shell
    /// skips these: the host has migrated them already, with the host's own configuration.
    /// </summary>
    bool HostOwned { get; }

    /// <summary>
    /// Applies the store's pending migrations, whatever <see cref="EfMigrateOptions.Policy"/> the host starts under. It starts
    /// nothing else. Several hosts may call it at once.
    /// </summary>
    Task MigrateAsync(CancellationToken cancellationToken);
}
