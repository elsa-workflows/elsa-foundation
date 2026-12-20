extern alias ActivityKit;

using System.Text.Json;
using Elsa.Activities.Graph.Runtime;
using Elsa.Activities.Graph.Runtime.Activities;
using Elsa.Activities.Runtime.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;
using Kit = ActivityKit::Elsa.Activities.Testing;
using Effect = global::Elsa.Activities.Effect;
using ActivityTransitionKind = global::Elsa.Activities.ActivityTransitionKind;

namespace Elsa.Activities.Graph.Tests;

public sealed class RegisteredCompleteTests
{
    [Theory]
    [InlineData("null", "done")]
    [InlineData("\"Approved\"", "Approved")]
    [InlineData("[\"notify\",\"approve\",\"notify\"]", "notify|approve")]
    [InlineData("17", null)]
    public async Task A_bound_computed_complete_sends_ordered_boundary_outcomes(string json, string? names)
    {
        using var document = JsonDocument.Parse(json);
        await Check(activity => activity.ComputedOutcome = document.RootElement, transition =>
        {
            if (names is null)
            {
                Assert.Equal(Complete.ComputedOutcomeInvalidFaultCode, transition.Fault?.Code);
                return;
            }

            Assert.Equal(ActivityTransitionKind.Complete, transition.Kind);
            var exits = Assert.IsAssignableFrom<IReadOnlyList<Effect>>(transition.Effects).Cast<Effect.BodyExit>().ToArray();
            Assert.Equal(names.Split('|'), exits.Select(exit => exit.Outcome));
            Assert.All(exits, exit => Assert.Equal(json, exit.ComputedSelection!.Value.GetRawText()));
        });
    }

    [Fact]
    public Task An_unbound_computation_preserves_the_literal_exit() =>
        Check(activity => activity.Outcome = "chosen", transition =>
        {
            var exit = Assert.IsType<Effect.BodyExit>(Assert.Single(transition.Effects!));
            Assert.Equal("chosen", exit.Outcome);
            Assert.Null(exit.ComputedSelection);
        });

    private static async Task Check(Action<Complete> bind, Action<global::Elsa.Activities.ActivityTransition> verify)
    {
        var services = new ServiceCollection();
        new GraphActivitiesRuntimeHostingFeature().ConfigureServices(services);
        using var provider = services.BuildServiceProvider();
        var registration = Assert.Single(provider.GetServices<RuntimeActivityRegistration>(), item => item.ActivityType == typeof(Complete));
        await Kit.ActivityConformance.Check(new Kit.ActivityScenario<Complete>(
            () => (Complete)ActivatorUtilities.CreateInstance(provider, registration.ActivityType),
            async run => verify(await run.ExecuteAsync(new("run", "exit", "", 0, "effect"))),
            (activity, _) => bind(activity)));
    }
}
