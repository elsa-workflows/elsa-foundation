using System.Reflection;
using Elsa.Activities;
using Elsa.Activities.Design.Core.Reconciliation;

namespace Elsa.Workflows;

/// <summary>The catalog id of the activity version that an activity class in this app has.</summary>
internal static class InstalledActivityVersion
{
    public static string IdOf(Type activity)
    {
        var declaration = activity.GetCustomAttribute<ActivityAttribute>()
            ?? throw new ArgumentException($"'{activity}' is not an activity: it has no [Activity] attribute with a type key.");
        return ActivityCatalogStableIds.VersionId(declaration.Type, VersionAttribute.Of(activity))!;
    }
}
