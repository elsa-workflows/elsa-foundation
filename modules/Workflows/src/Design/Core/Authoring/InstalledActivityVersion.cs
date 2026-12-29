using Elsa.Activities;
using Elsa.Activities.Design.Core.Reconciliation;

namespace Elsa.Workflows;

/// <summary>The catalog id of the activity version that an activity class in this app has.</summary>
internal static class InstalledActivityVersion
{
    public static string IdOf(Type activity) =>
        ActivityCatalogStableIds.VersionId(ActivityAttribute.KeyOf(activity), VersionAttribute.Of(activity))!;
}
