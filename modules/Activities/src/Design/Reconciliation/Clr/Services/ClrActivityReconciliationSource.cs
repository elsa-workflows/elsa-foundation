using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Design.Core.Reconciliation.Models;
using Microsoft.Extensions.Options;

namespace Elsa.Activities.Design.Reconciliation.Clr.Services;

/// <summary>Contributes one catalog row per discoverable activity in the installed activity registry.</summary>
public sealed class ClrActivityReconciliationSource(
    IOptions<ClrReconciliationOptions> options,
    IActivityRegistry activityRegistry) : IActivityReconciliationSource
{
    public string SourceId => options.Value.SourceId;

    public string SourceKind => "CLR";

    /// <summary>Project one installed registration using exactly the contract contributed to the catalog.</summary>
    public static ActivityVersionReconciliationModel Describe(ActivityRegistration registration) =>
        RegisteredActivityCatalogModel.From(registration);

    public ValueTask<IEnumerable<ActivityVersionReconciliationModel>> Read(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult<IEnumerable<ActivityVersionReconciliationModel>>(activityRegistry.All
            .Where(registration => registration.Descriptor.Presentation.IsDiscoverable)
            .Select(Describe).ToArray());
    }
}
