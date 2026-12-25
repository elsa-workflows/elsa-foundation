using Elsa.Activities.Design.Core.Reconciliation.Models;
using Elsa.Activities.Design.Reconciliation.Clr.Options;
using Elsa.Activities.Design.Reconciliation.Clr.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Elsa.Activities.Design.Tests.Unit;

/// <summary>The outcome facets that the catalog reads from activity registrations.</summary>
public sealed class RegisteredActivityCatalogTests
{
    // Spec 1256 FR-005, FR-006: a Switch ends on one outcome per case, named after its label, and on every matching
    // label in MatchAny mode. The descriptor names the case slot and carries no source, so a reader of outcomes taken from
    // an input's values does not read the slot as an input.
    [Fact]
    public async Task Switch_describes_one_outcome_per_case_label()
    {
        var model = await ReadAsync<Switch.Activities.Switch>();
        var facet = model.DesignFacets.Single(facet => facet.Kind == "elsa.outcomes").Payload;

        Assert.Equal(["Default", "Break"], facet.GetProperty("ports").EnumerateArray().Select(port => port.GetProperty("name").GetString()));
        var dynamicOutcomes = facet.GetProperty("dynamicOutcomes");
        Assert.Equal("labelPerCase", dynamicOutcomes.GetProperty("kind").GetString());
        Assert.Equal("Switch.Case", dynamicOutcomes.GetProperty("slot").GetString());
        Assert.Equal("mode", dynamicOutcomes.GetProperty("modeProperty").GetString());
        Assert.Equal("MatchAny", dynamicOutcomes.GetProperty("everyMatchMode").GetString());
        Assert.False(dynamicOutcomes.TryGetProperty("source", out _));
        var slot = model.DesignFacets.Single(facet => facet.Kind == "elsa.switch.structure").Payload.GetProperty("slots").EnumerateArray()
            .Single(slot => slot.GetProperty("name").GetString() == "Switch.Case");
        Assert.Equal("match", slot.GetProperty("labelProperty").GetString());
    }

    private static async Task<ActivityVersionReconciliationModel> ReadAsync<T>() where T : class, IActivityImplementation
    {
        await using var provider = new ServiceCollection().AddActivity<T>().BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        var source = new ClrActivityReconciliationSource(
            new ClrAssemblyScanner(new ActivityTypeVersionResolver(), new ActivityTypeCategoryResolver(), NullLogger<ClrAssemblyScanner>.Instance),
            Options.Create(new ClrReconciliationOptions()), scope.ServiceProvider.GetRequiredService<IActivityRegistry>());
        return Assert.Single(await source.Read(CancellationToken.None));
    }
}
