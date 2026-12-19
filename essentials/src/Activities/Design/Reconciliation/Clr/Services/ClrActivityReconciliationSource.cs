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
    private readonly Type[] _registeredTypes = registeredActivities?.Select(registration => registration.ActivityType).ToArray() ?? [];

    public string SourceId => _options.ResolvedSourceId;

    public string SourceKind => "CLR";

    public ValueTask<IEnumerable<ActivityVersionReconciliationModel>> Read(CancellationToken cancellationToken) =>
        ValueTask.FromResult(ReadVersions(cancellationToken));

    internal IEnumerable<ActivityVersionReconciliationModel> ReadVersions(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (activityRegistry is null)
            return scanner.Scan(_options.ResolvedFolderPath);

        var catalog = scanner is ClrAssemblyScanner declaredScanner ? declaredScanner.ReadRegistered(_registeredTypes) : [];
        var legacyFormats = catalog.ToDictionary(model => (model.ActivityTypeKey, model.Version));
        var versions = activityRegistry.All.Where(registration => registration.Descriptor.Presentation.IsDiscoverable)
            .Select(registration =>
            {
                var descriptor = registration.Descriptor;
                var legacy = legacyFormats.GetValueOrDefault((descriptor.Type, descriptor.Version));
                var model = RegisteredActivityCatalogModel.From(descriptor, legacy);
                return legacy is null && _options.RegisteredClrVersions.GetValueOrDefault(descriptor.Type) == descriptor.Version
                    ? model with { ProviderKey = ClrAssemblyScanner.ProviderKey }
                    : model;
            });
        return versions.ToArray();
    }
}
