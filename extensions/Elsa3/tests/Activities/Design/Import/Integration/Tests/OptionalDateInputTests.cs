using Elsa.Workflows.Runtime.Core.Models;
using Elsa3.Activities.Design.Import.Integration.Tests.Support;
using Elsa3.Activities.Design.Import.Models;
using Xunit;

namespace Elsa3.Activities.Design.Import.Integration.Tests;

/// <summary>
/// #6466: an Elsa 3 reusable with an optional DateTime input imports, publishes and runs. Elsa 3 held null in an input its
/// caller left out, so the input converts as <c>DateTime?</c>: the body reads null when it is left out, and the passed
/// value otherwise.
/// </summary>
public sealed class OptionalDateInputTests
{
    [Theory]
    [InlineData(null, "Unset")]
    [InlineData("2030-01-02T03:04:05Z", "Set")]
    public async Task A_body_reads_null_from_a_date_input_its_caller_left_out(string? expiresAt, string outcome)
    {
        await using var host = await Elsa3ImportHost.StartAsync();
        var (apply, items, caller) = await host.ImportCalledAsync("optional-date-input", "optional-date-input-v1",
            expiresAt is null ? null : new Dictionary<string, string> { ["expiresAt"] = expiresAt }, "reusable-optional-date-input");
        var state = Assert.Single(apply.Body["publications"]!.AsArray());
        Assert.True((int?)state!["status"] == (int)ReusableActivityPublicationStatus.Published, state.ToJsonString());
        var reusable = Assert.Single(items);

        var run = await host.RunAsync(caller);

        Assert.True(run.Workflow?.Status == WorkflowExecutionStatus.Completed, run.Describe());
        var activity = Assert.Single(run.Activities, activityState => activityState.Execution.ActivityType == Elsa3ImportHost.Required(reusable, "activityTypeKey"));
        Assert.Equal(new[] { outcome }, activity.Completion?.OutcomeNames);
    }
}
