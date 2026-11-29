namespace Elsa3.Mapping.Conversion;

/// <summary>
/// What an engineer can do about a reusable workflow Elsa 4 graph activities do not hold. Each text names what is
/// unsupported and the change to the Elsa 3 workflow that makes it import.
/// </summary>
/// <remarks>
/// The advice rests on how Elsa 3 runs a reusable workflow: as a composite inside the execution context of the workflow
/// that uses it. Its variables are its own, but Correlate, SetName and Finish act on that calling workflow instance. Elsa 4
/// keeps that for Correlate and Set Name (spec 1244), and does not for Finish.
/// </remarks>
internal static class Elsa3ReusableGuidance
{
    /// <summary>
    /// How a workflow that stops being reusable is still called, and what that costs: the import does not carry a captured
    /// Elsa 3 Execute Workflow result over, so a caller that uses an output is rewired after import, to the Elsa 4 Dispatch
    /// Workflow's <c>Result</c>, which holds the child's outputs when it waits for completion.
    /// </summary>
    internal const string ImportAsRegularWorkflow =
        "clear 'Usable as activity' on this workflow in Elsa 3 and re-export: it then imports as a regular workflow, " +
        "and every workflow that uses it as an activity must call it with Dispatch Workflow or Execute Workflow instead. " +
        ReadOutputsAfterImport;

    /// <summary>What a caller that switches to Dispatch or Execute Workflow loses in the import, and how it gets it back.</summary>
    internal const string ReadOutputsAfterImport =
        "The import does not carry the called workflow's outputs over: a captured Execute Workflow result is refused " +
        "(ELS3-ACTIVITY-OUTPUT-NOT-REPRESENTABLE). A caller that uses an output reads it after import from the Elsa 4 " +
        "Dispatch Workflow's Result, which holds the outputs when it waits for completion.";

    /// <summary>
    /// Spec 1244 FR-013: Finish in a reusable body. What Elsa 3 did, why Elsa 4 does not, the supported restructuring, and
    /// why moving the Finish into a called workflow is not the same.
    /// </summary>
    internal const string Finish =
        "In Elsa 3, Finish inside a reusable workflow ends the whole workflow that uses it: the caller's other branches are " +
        "cut off, and the activity itself never completes or returns its outputs. Elsa 4 does not do this, by design: what an " +
        "activity does to its caller is visible in the caller's own graph, through the outcomes the activity completes with, " +
        "so a caller's control flow never ends because of something its graph does not show. To keep the behaviour, replace " +
        "the Finish with a Complete that names a new outcome (for example 'Finished') and declare that outcome on the " +
        "reusable workflow; then, in each workflow that uses this activity, connect that outcome to a Finish. Moving the " +
        "Finish into a workflow called with Dispatch Workflow or Execute Workflow is not equivalent: it would end that " +
        "called workflow, not the caller.";

    /// <summary>Spec 1244 FR-010: a reusable Set Output that names an output the workflow does not declare.</summary>
    public static string UndeclaredOutput(string outputName) =>
        $"Elsa 4 lets a reusable activity's body set only its own declared outputs; it never sets the calling workflow's " +
        $"output. Declare an output named '{outputName}' on this reusable workflow in Elsa 3 and re-export, or remove the " +
        "Set Output if no workflow that uses this activity reads it.";
}
