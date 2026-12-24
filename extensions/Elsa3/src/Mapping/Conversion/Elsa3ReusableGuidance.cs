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
        ReadCalledOutputs;

    /// <summary>How a caller that switches to Execute Workflow keeps reading the called workflow's outputs, in Elsa 3.</summary>
    internal const string ReadCalledOutputs =
        "A caller that uses an output of the called workflow keeps it this way, in Elsa 3: use Execute Workflow, capture its Result " +
        "into a variable of type Object, and read the output from that variable's Output member. " +
        "Before: activity 'AcmeCheckOrder' with its output 'AcmeTotal' captured into variable 'AcmeTotal'. " +
        "After: Execute Workflow with the literal workflow definition id of 'AcmeCheckOrder', the same inputs as a JSON object in Input, " +
        "and Result captured into variable 'AcmeCheck' (type Object); a script reads 'getAcmeCheck().Output.AcmeTotal'. " +
        "That capture and that read convert. Check: every place that read the activity's outputs now reads them from the Result variable, " +
        "and the caller goes on only when the called workflow has finished (Elsa 4 always waits for it).";

    /// <summary>
    /// Spec 1244 FR-013: Finish in a reusable body. What Elsa 3 did, why Elsa 4 does not, the supported restructuring, and
    /// why moving the Finish into a called workflow is not the same.
    /// </summary>
    internal const string Finish =
        "In Elsa 3, Finish inside a reusable workflow ends the whole workflow that uses it: the caller's other branches are " +
        "cut off, and the activity itself never completes or returns its outputs. Elsa 4 does not do this, by design: what an " +
        "activity does to its caller is visible in the caller's own graph, through the outcomes the activity completes with, " +
        "so a caller's control flow never ends because of something its graph does not show. To keep the behaviour, make " +
        "these changes in Elsa 3 and run the migration again. " +
        "(1) In this reusable workflow, replace the Finish with a Complete that names a new outcome (for example 'Finished'). In the exported JSON the activity's 'type' becomes 'Elsa.Complete', and it gets this member: " +
        "\"outcomes\": { \"typeName\": \"String\", \"expression\": { \"type\": \"Literal\", \"value\": \"Finished\" } }. The Complete stays " +
        "in the same place: a Complete ends the reusable activity from any depth (inside a For Each body or a branch too), " +
        "in Elsa 3 and after conversion, so it need not move. " +
        "(2) Declare that outcome on the reusable workflow (in its JSON: the top-level 'outcomes' list). When the workflow declared no outcomes until now, declare 'Done' " +
        "as well: without a declared outcome the activity had one port, 'Done', which is where it leaves when its body " +
        "ends by itself, and declaring only the new outcome would take that port and its connections away in every caller. " +
        "(3) In each workflow that uses this activity, connect the new outcome to a Finish (in the JSON: a connection whose 'source.port' is the outcome's name). " +
        "(4) When such a caller is itself usable as an activity, a Finish there is refused for the same reason: connect the " +
        "new outcome to a Complete that names the same outcome instead, declare it on that caller too, and repeat this in " +
        "its callers, until a workflow that is not usable as an activity, which gets the Finish. " +
        "Before: reusable 'AcmeCheckOrder' holds a Finish; workflow 'AcmeOrders' uses 'AcmeCheckOrder'. " +
        "After: 'AcmeCheckOrder' holds Complete 'Finished' and declares outcomes 'Done' and 'Finished'; in 'AcmeOrders' the " +
        "'Finished' port of 'AcmeCheckOrder' leads to a Finish. " +
        "Check: every workflow that uses this activity, directly or through another reusable workflow, has the new outcome " +
        "connected; a caller that leaves it unconnected goes on where Elsa 3 ended. Moving the " +
        "Finish into a workflow called with Dispatch Workflow or Execute Workflow is not equivalent: it would end that " +
        "called workflow, not the caller.";

    /// <summary>Spec 1244 FR-010: a reusable Set Output that names an output the workflow does not declare.</summary>
    public static string UndeclaredOutput(string outputName) =>
        $"In Elsa 3 a Set Output set the nearest activity around it that declares an output of that name. This reusable workflow declares no '{outputName}', " +
        $"so the Set Output set the output '{outputName}' of a reusable workflow this one runs inside, when that declares it, and otherwise the output '{outputName}' of the workflow that was running. " +
        "Elsa 4 lets a reusable activity's body set only its own declared outputs; it never sets the calling workflow's output. Two changes convert, and only the first keeps the behaviour. " +
        $"(1) In Elsa 3, declare an output named '{outputName}' on this reusable workflow. The Set Output then sets that output, in Elsa 3 as well, and no longer the caller's. " +
        $"So in every workflow that uses this activity and relied on its own output '{outputName}' being set: capture the activity's '{outputName}' output into a variable, and add a Set Output '{outputName}' from that variable after the activity. Then run the migration again. " +
        "Before: reusable 'AcmeCheckOrder' holds Set Output 'AcmeVerdict' and declares no such output; workflow 'AcmeOrders' uses 'AcmeCheckOrder', and its output 'AcmeVerdict' is read by what started it. " +
        "After: 'AcmeCheckOrder' declares output 'AcmeVerdict'; in 'AcmeOrders' the activity's 'AcmeVerdict' is captured into variable 'AcmeVerdictValue', and a Set Output 'AcmeVerdict' with the value 'return getAcmeVerdictValue();' follows the activity. " +
        $"How to tell whether a workflow that uses this activity relied on it: something reads that workflow's output '{outputName}'. Look at the readers: " +
        $"a workflow that starts it with Execute Workflow and reads '.Output.{outputName}' of the Result, and whatever starts it from outside and reads the finished instance's output. " +
        $"Its own 'outputs' list does not settle it: Elsa 3 set the output whether or not the running workflow declared it. " +
        $"A caller that itself sets '{outputName}' with a Set Output after this activity, on every path, did not rely on it: its own value replaced this one. " +
        $"(2) Remove the Set Output. That is safe only when nothing reads the output '{outputName}' of any workflow that uses this activity, directly or through another reusable workflow; otherwise that output is no longer set. " +
        $"Check: run each workflow that uses this activity in Elsa 3 after the change and compare its output '{outputName}' with what it gave before.";
}
