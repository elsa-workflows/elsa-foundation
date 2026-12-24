extern alias ActivityContracts;

using System.Reflection;
using Elsa.Activities.Design.Core.Reconciliation;
using Elsa.Activities.Runtime.Core.Attributes;

namespace Elsa.Workflows;

/// <summary>The catalog id of the activity version that an activity class in this app has.</summary>
internal static class InstalledActivityVersion
{
    public static string IdOf(Type activity)
    {
        if (activity.GetCustomAttribute<ActivityContracts::Elsa.Activities.ActivityAttribute>() is { } registered)
            return ActivityCatalogStableIds.VersionId(registered.Type, ActivityContracts::Elsa.Activities.ActivityClassDescriptor.ReadVersion(activity))!;

        var typeKey = ActivityTypeMetadata.GetDeclaredActivityType(activity)
            ?? throw new ArgumentException($"'{activity}' is not an activity: it has no [Activity] attribute with a type key.");
        return ActivityCatalogStableIds.VersionId(typeKey, ActivityTypeMetadata.GetRegisteredVersion(activity))!;
    }
}
