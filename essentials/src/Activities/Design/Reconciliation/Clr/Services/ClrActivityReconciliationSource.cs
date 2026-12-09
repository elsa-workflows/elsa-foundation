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

    public ValueTask<IEnumerable<ActivityVersionReconciliationModel>> Read(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (activityRegistry is null)
            return ValueTask.FromResult<IEnumerable<ActivityVersionReconciliationModel>>(scanner.Scan(_options.ResolvedFolderPath));

        var catalog = scanner is ClrAssemblyScanner declaredScanner ? declaredScanner.ReadRegistered(_registeredTypes) : [];
        var snapshot = activityRegistry.All;
        var registeredVersions = snapshot.ToDictionary(registration => (registration.Descriptor.Type, registration.Descriptor.Version));
        var legacyKeys = catalog.Select(model => (model.ActivityTypeKey, model.Version)).ToHashSet();
        // The transitional CLR registrations keep their existing metadata projection and persisted version hashes.
        var legacy = catalog.Where(model => registeredVersions.ContainsKey((model.ActivityTypeKey, model.Version)));
        var descriptors = snapshot.Where(registration => registration.Descriptor.Presentation.IsDiscoverable &&
                !legacyKeys.Contains((registration.Descriptor.Type, registration.Descriptor.Version)))
            .Select(registration => RegisteredActivityCatalogModel.From(registration.Descriptor));
        return ValueTask.FromResult<IEnumerable<ActivityVersionReconciliationModel>>([.. legacy, .. descriptors]);
    }
}
