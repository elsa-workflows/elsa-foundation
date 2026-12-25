using Elsa.Workflows.Runtime.Core.Contracts;

namespace Elsa3.Migration.Tooling;

/// <summary>
/// The storage drivers a migrated definition may name: any, because the host that will run it can register drivers this one
/// does not have. A driver that is registered here still says which types it stores.
/// </summary>
internal sealed class TargetHostStorageDrivers(IRuntimeDurableValueStorageDriverRegistry registered) : IRuntimeDurableValueStorageDriverRegistry
{
    public IReadOnlyCollection<string> DriverKeys => registered.DriverKeys;

    public IRuntimeDurableValueStorageDriver GetRequired(string driverKey) => registered.GetRequired(driverKey);

    public bool Contains(string driverKey) => true;

    public bool Stores(string driverKey, string typeAlias) => !registered.Contains(driverKey) || registered.Stores(driverKey, typeAlias);
}
