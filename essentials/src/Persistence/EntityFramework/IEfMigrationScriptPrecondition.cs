namespace Elsa.Persistence.EntityFramework;

/// <summary>
/// A provider context whose generated migration script must refuse some databases. Only PostgreSQL scripts use it: there a
/// statement that fails also undoes the schema changes of its transaction.
/// </summary>
public interface IEfMigrationScriptPrecondition
{
    /// <summary>
    /// The SQL that fails on a database the migrations must not touch. It runs first in every transaction of the script, so it
    /// must also accept a database that has only some of the migrations. It changes nothing itself.
    /// </summary>
    string GetMigrationScriptPrecondition();
}
