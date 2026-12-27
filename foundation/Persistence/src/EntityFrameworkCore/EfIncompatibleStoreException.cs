using Elsa.Persistence.Schema;

namespace Elsa.Persistence.EntityFrameworkCore;

/// <summary>
/// The refusal of a database that a module's migrations cannot continue from, as the context's <see cref="IEfMigrationPrecondition"/>
/// reported it. Nothing was applied, and no migration resolves it.
/// </summary>
public sealed class EfIncompatibleStoreException(string module, string reason)
    : InvalidOperationException($"EF module '{module}' cannot use this database. {reason}"), IEfModuleRefusal
{
    public string Module { get; } = module;
    public string Code => IEfModuleRefusal.IncompatibleStoreCode;
    public IReadOnlyList<string> PendingMigrations => [];
    public string? Command => null;
}
