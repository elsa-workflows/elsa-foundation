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
    IActivityTypeCategoryResolver categoryResolver,
    IOptions<ClrReconciliationOptions> options,
    IActivityRegistry? activityRegistry = null) : IActivityReconciliationSource
{
    private readonly ClrReconciliationOptions _options = options.Value;

    public string SourceId => _options.ResolvedSourceId;

    public string SourceKind => "CLR";

    public ValueTask<IEnumerable<ActivityVersionReconciliationModel>> Read(CancellationToken cancellationToken) =>
        ValueTask.FromResult(ReadVersions(cancellationToken));

    internal bool UsesInstalledRegistrations => activityRegistry is not null;

    internal IEnumerable<ActivityVersionReconciliationModel> ReadVersions(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return activityRegistry is null
            ? scanner.Scan(_options.ResolvedFolderPath)
            : DiscoverableRegistrations().Select(registration => Project(registration).Model).ToArray();
    }

    internal IEnumerable<(ActivityVersionReconciliationModel Model, Type? ClrType)> ReadMatchingVersions(
        string key, string version, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return activityRegistry is null
            ? scanner.Scan(_options.ResolvedFolderPath)
                .Where(model => model.ActivityTypeKey == key && model.Version == version)
                .Select(model => (model, (Type?)null))
            : DiscoverableRegistrations()
                .Where(registration => registration.Descriptor.Type == key && registration.Descriptor.Version == version)
                .Select(Project);
    }

    private IEnumerable<ActivityRegistration> DiscoverableRegistrations() =>
        activityRegistry!.All.Where(registration => registration.Descriptor.Presentation.IsDiscoverable);

    private (ActivityVersionReconciliationModel Model, Type? ClrType) Project(ActivityRegistration registration)
    {
        var descriptor = registration.Descriptor;
        var implementation = registration.ImplementationType;
        // Only the class that supplied this exact CLR row can supply its serialized shape.
        var legacy = implementation is not null && scanner is ClrAssemblyScanner declaredScanner
            ? declaredScanner.ReadRegistered([implementation]).SingleOrDefault(model =>
                model.ActivityTypeKey == descriptor.Type && model.Version == descriptor.Version)
            : null;
        var category = descriptor.Presentation.Category ??
            (implementation is null ? null : categoryResolver.Resolve(implementation, implementation.Assembly));
        var model = RegisteredActivityCatalogModel.From(descriptor, category, legacy);
        if (legacy is null && _options.RegisteredClrVersions.GetValueOrDefault(descriptor.Type) == descriptor.Version)
            model = model with { ProviderKey = ClrAssemblyScanner.ProviderKey };
        return (model, legacy is null ? null : implementation);
    }
}
