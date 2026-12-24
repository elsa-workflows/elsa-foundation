extern alias ActivityContracts;

using System.Text.Json;
using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;
using Registered = ActivityContracts::Elsa.Activities;

namespace Elsa.Activities.Primitives.Activities;

/// <summary>
/// Writes one hydrated line of text and returns one atomic unit result.
/// </summary>
// ReplaySafe (#2581): the body writes one console line from its materialized input and returns a constant
// transition. A crash before the next commit runs it again and writes the line twice; no workflow state differs.
// The text is written out of the workflow to the console, so a secret binding is refused there.
// ADR 0093 (spec 1230): meets C1-C10; C7/C8: a re-run writes the console line again, no workflow state differs; synchronous.
[BackgroundExecutionSafe]
[ActivityContracts::Elsa.Activities.EffectFree]
[RefusesSecretBinding("text", SecretBindingRefusalReason.EchoedToOutput)]
[Activity(TypeKey, Icon = "Terminal")]
[ActivityOutcome("Done")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class WriteLine : Activity<ActivityUnit>, Registered.IActivity
{
    internal const string TypeKey = "Elsa.WriteLine";

    /// <summary>The text to write.</summary>
    [ActivityInput(Key = "text")]
    [Registered.ActivityInput(Key = "text")]
    [Required]
    public string? Text { get; set; }

    /// <summary>Writes the hydrated text to the console and completes with a unit result.</summary>
    protected override ValueTask<ActivityTransition<ActivityUnit>> ExecuteAsync(ActivityExecutionContext context)
    {
        Console.WriteLine(Text);
        return ValueTask.FromResult(ActivityTransition.Complete(ActivityUnit.Value));
    }

    ValueTask<Registered.ActivityTransition> Registered.IActivity.ExecuteAsync(Registered.ActivityExecutionContext context)
    {
        Console.WriteLine(Text);
        return ValueTask.FromResult(new Registered.ActivityTransition(Registered.ActivityTransitionKind.Complete,
            JsonSerializer.SerializeToElement(ActivityUnit.Value)));
    }
}
