using Elsa.Activities.Composition;
using System.Text.Json;

namespace Elsa.Activities.Primitives.Activities;

/// <summary>
/// Writes one hydrated line of text and returns one atomic unit result.
/// </summary>
// ReplaySafe (#2581): the body writes one console line from its materialized input and returns a constant
// transition. A crash before the next commit runs it again and writes the line twice; no workflow state differs.
// The text is written out of the workflow to the console, so a secret binding is refused there.
[RefusesSecretBinding("text", SecretBindingRefusalReason.EchoedToOutput)]
[Activity(TypeKey, Icon = "Terminal")]
[ActivityOutcome("Done")]
[Characteristic<MayHaveExternalEffects>(true, "Console output can be repeated after replay.")]
[Characteristic<MayStartWorkflow>(false, "Does not directly start a workflow.")]
[CharacteristicAttribute<MaySuspend>(false, "Writes a line and completes inline.")]
[ActivitySideEffectProfile(SideEffectProfile.ReplaySafe)]
public sealed class WriteLine : Activity<ActivityUnit>
{
    internal const string TypeKey = "Elsa.WriteLine";

    /// <summary>The text to write; without one, the line is empty.</summary>
    [ActivityInput(Key = "text", UIHint = ActivityInputUIHints.MultiLine)]
    public string? Text { get; set; }

    /// <summary>Writes the hydrated text to the console and completes with a unit result.</summary>
    protected override ValueTask<ActivityTransition> ExecuteAsync(ActivityExecutionContext context)
    {
        Console.WriteLine(Text);
        return ValueTask.FromResult(Complete(ActivityUnit.Value));
    }
}
