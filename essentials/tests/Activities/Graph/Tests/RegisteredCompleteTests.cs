using System.Text.Json;
using Elsa.Activities.Graph.Runtime.Activities;
using Xunit;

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
        IActivity activity = new Complete { ComputedOutcome = document.RootElement };
        var transition = await activity.ExecuteAsync(new("run", "exit", "", 0, "effect"));

        if (names is null)
        {
            Assert.Equal(Complete.ComputedOutcomeInvalidFaultCode, transition.Fault?.Code);
            return;
        }

        Assert.Equal(ActivityTransitionKind.Complete, transition.Kind);
        var exits = Assert.IsAssignableFrom<IReadOnlyList<Effect>>(transition.Effects).Cast<Effect.BodyExit>().ToArray();
        Assert.Equal(names.Split('|'), exits.Select(exit => exit.Outcome));
        Assert.All(exits, exit => Assert.Equal(json, exit.ComputedSelection!.Value.GetRawText()));
    }

    [Fact]
    public async Task An_unbound_computation_preserves_the_literal_exit()
    {
        IActivity activity = new Complete { Outcome = "chosen" };
        var transition = await activity.ExecuteAsync(new("run", "exit", "", 0, "effect"));

        var exit = Assert.IsType<Effect.BodyExit>(Assert.Single(transition.Effects!));
        Assert.Equal("chosen", exit.Outcome);
        Assert.Null(exit.ComputedSelection);
    }
}
