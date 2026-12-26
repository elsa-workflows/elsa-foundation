using Elsa.Activities;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Elsa3.Mapping.ActivityMap;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// An Elsa 3 activity may only convert to an Elsa 4 activity that runs. One that a 4.0 host registers but refuses to
/// start would convert without a finding and leave a workflow that can't be published.
/// </summary>
public sealed class MappedActivitiesRunTests
{
    [Fact]
    public async Task Every_activity_that_the_map_converts_to_can_start_on_a_host()
    {
        await using var host = await Elsa3ImportHost.StartAsync(withHttp: true);
        var map = host.Shell.ServiceProvider.GetRequiredService<IElsa3ActivityMap>();
        var registered = host.Shell.ServiceProvider.GetRequiredService<IActivityRegistry>().All
            .ToLookup(registration => registration.Descriptor.Type, StringComparer.Ordinal);

        var targets = map.Entries.Select(entry => entry.Target).OfType<Elsa3ActivityTarget.CatalogActivity>()
            .Select(target => target.ActivityTypeKey).Distinct(StringComparer.Ordinal).ToArray();

        Assert.NotEmpty(targets);
        Assert.Empty(targets.Where(target => !registered[target].Any(registration => registration.Unavailable is null)));
    }
}
