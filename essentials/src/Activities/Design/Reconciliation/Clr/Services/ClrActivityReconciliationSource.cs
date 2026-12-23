using Elsa.Activities.Design.Reconciliation.Clr.Contracts;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Runtime.Core.Models;
using Microsoft.Extensions.Options;

namespace Elsa.Activities.Design.Reconciliation.Clr.Services;

/// <summary>
/// An <see cref="IActivityReconciliationSource"/> that contributes activity-version rows read from
/// the composed activity registry. Hosts without that registry can still scan CLR assemblies on disk.
/// </summary>
public sealed class ClrActivityReconciliationSource(
    IClrAssemblyScanner scanner,
    IOptions<ClrReconciliationOptions> options,
    IEnumerable<RuntimeActivityRegistration>? registeredActivities = null,
    IActivityRegistry? activityRegistry = null) : IActivityReconciliationSource
{
    private readonly ClrReconciliationOptions _options = options.Value;

    public string SourceId => _options.ResolvedSourceId;

    public string SourceKind => "CLR";

    public ValueTask<IEnumerable<ActivityVersionReconciliationModel>> Read(CancellationToken cancellationToken) =>
        ValueTask.FromResult(ReadVersions(cancellationToken));

    internal IEnumerable<ActivityVersionReconciliationModel> ReadVersions(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (activityRegistry is null)
            return scanner.Scan(_options.ResolvedFolderPath);

        // Preserve the old constructor for installed callers. A composed catalog derives its CLR carrier
        // from the registration it is projecting, so an opaque source cannot borrow another class's carrier.
        _ = registeredActivities;
        var versions = activityRegistry.All.Where(registration => registration.Descriptor.Presentation.IsDiscoverable)
            .Select(registration =>
            {
                var descriptor = registration.Descriptor;
                var legacy = registration.ImplementationType is { } implementation && scanner is ClrAssemblyScanner declaredScanner
                    ? declaredScanner.ReadRegistered([implementation]).SingleOrDefault(model =>
                        model.ActivityTypeKey == descriptor.Type && model.Version == descriptor.Version)
                    : null;
                var model = RegisteredActivityCatalogModel.From(descriptor, legacy);
                return legacy is null && _options.RegisteredClrVersions.GetValueOrDefault(descriptor.Type) == descriptor.Version
                    ? model with { ProviderKey = ClrAssemblyScanner.ProviderKey }
                    : model;
            });
        return versions.ToArray();
    }
}
