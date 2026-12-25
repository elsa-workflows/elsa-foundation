using Elsa.Activities;
using Elsa.Activities.Design.Core.Reconciliation;
using Microsoft.Extensions.DependencyInjection;

namespace Elsa.Migration.Host.Tests.Support;

/// <summary>The catalog version id of a registered activity, computed the way the catalog computes it.</summary>
internal static class CatalogIds
{
    public static string VersionIdOf<TActivity>() where TActivity : class, IActivityImplementation
    {
        var descriptor = Describe<TActivity>();
        return VersionIdOf(descriptor.Type, descriptor.Version);
    }

    public static string TypeKeyOf<TActivity>() where TActivity : class, IActivityImplementation => Describe<TActivity>().Type;

    public static string VersionIdOf(string activityTypeKey, string version) =>
        ActivityCatalogStableIds.VersionId(activityTypeKey, version)
        ?? throw new InvalidOperationException($"No catalog version id for '{activityTypeKey}' {version}.");

    private static ActivityDescriptor Describe<TActivity>() where TActivity : class, IActivityImplementation
    {
        using var services = new ServiceCollection().AddActivity<TActivity>().BuildServiceProvider();
        using var scope = services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IActivityRegistry>().All.Single().Descriptor;
    }
}
