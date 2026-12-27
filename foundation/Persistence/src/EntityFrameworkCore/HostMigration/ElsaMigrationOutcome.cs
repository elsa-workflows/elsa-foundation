using Elsa.Hosting;

namespace Elsa.Persistence.EntityFrameworkCore.HostMigration;

/// <summary>What one <see cref="ElsaMigrationHostExtensions.MigrateElsaAsync"/> call has migrated so far.</summary>
internal sealed class ElsaMigrationOutcome
{
    private readonly List<EfPostMigrationRequiredException> _dataSteps = [];
    private int _migrated;

    /// <summary>
    /// Migrates <paramref name="stores"/> in turn. A required data step does not stop the rest: it says nothing about their
    /// schemas, so <see cref="EnsureComplete"/> reports it at the end.
    /// </summary>
    public async Task MigrateAsync(IEnumerable<IElsaStoreMigration> stores, CancellationToken cancellationToken)
    {
        foreach (var store in stores)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                await store.MigrateAsync(cancellationToken);
            }
            catch (EfPostMigrationRequiredException required)
            {
                _dataSteps.Add(required);
            }
            _migrated++;
        }
    }

    public void EnsureComplete()
    {
        if (_migrated == 0)
            throw new InvalidOperationException("Elsa is not enabled with these settings: no Elsa store was found, so nothing was migrated.");
        if (_dataSteps.Count == 1)
            throw _dataSteps[0];
        if (_dataSteps.Count > 1)
            throw new AggregateException("Migrations applied. Several modules have post-migration actions that have not been run.", _dataSteps);
    }
}
