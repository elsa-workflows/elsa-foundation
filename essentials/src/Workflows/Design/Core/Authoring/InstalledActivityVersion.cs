extern alias ActivityContracts;

using System.Reflection;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Runtime.Core.Attributes;

namespace Elsa.Workflows.Design.Core.Authoring;

/// <summary>The catalog id of the activity version that an activity class in this app has.</summary>
internal static class InstalledActivityVersion
{
    public static string IdOf(Type activity)
    {
        var typeKey = activity.GetCustomAttribute<ActivityContracts::Elsa.Activities.ActivityAttribute>()?.Type
            ?? ActivityTypeMetadata.GetDeclaredActivityType(activity)
            ?? throw new ArgumentException($"'{activity}' is not an activity: it has no [Activity] attribute with a type key.");
        return ActivityCatalogStableIds.VersionId(typeKey, ActivityTypeMetadata.GetRegisteredVersion(activity))!;
    }

    /// <summary>
    /// The sequence that a workflow, a branch and a loop body consist of. This project cannot refer to its class, but the two are
    /// released together, under one version.
    /// </summary>
    public static string SequenceId { get; } = ActivityCatalogStableIds.VersionId(
        "Elsa.Sequence", ActivityTypeMetadata.GetRegisteredVersion(typeof(InstalledActivityVersion)))!;
}
