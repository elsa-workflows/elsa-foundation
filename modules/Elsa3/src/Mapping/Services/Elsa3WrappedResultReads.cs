using System.Text.Json;
using Elsa3.Models;

namespace Elsa3.Mapping.Services;

/// <summary>
/// A read of a variable an Elsa 3 ExecuteWorkflow captured its <c>Result</c> into (spec 1245 FR-010). Elsa 3's value was
/// an <c>ExecuteWorkflowResult</c> wrapping the child's output; Elsa 4 captures the dispatch's <c>Output</c>, so each read
/// is rewritten to the Elsa 4 value it stood for. <paramref name="ProducerNodeId"/> is the capturing node, whose own
/// outputs the WorkflowInstanceId, SubStatus and whole-value rows read; <paramref name="ProducerReadIssue"/> is why that
/// node's outputs cannot be read from this consumer (another structural frame, or not before it), or null.
/// </summary>
internal sealed record Elsa3WrappedResultRead(string ProducerNodeId, Elsa3ExpressionRewriteIssue? ProducerReadIssue);

/// <summary>The FR-010 rewrite of a wrapped Execute Workflow result read, and its refusal texts.</summary>
internal static class Elsa3WrappedResultReads
{
    /// <summary>The Elsa 4 DispatchWorkflow outputs the rewritten reads bind to.</summary>
    internal const string ChildWorkflowExecutionIdOutput = "ChildWorkflowExecutionId";
    internal const string StatusOutput = "Status";

    /// <summary>The members of Elsa 3's <c>ExecuteWorkflowResult</c>, in its key order.</summary>
    internal static readonly string[] Elsa3Members =
        ["WorkflowDefinitionVersionId", "WorkflowInstanceId", "CorrelationId", "Status", "SubStatus", "Output"];

    /// <summary>
    /// The Elsa 3 member a script's member name read, or null when it read none (#6465). Elsa 3 evaluated JavaScript with
    /// Jint, which finds a .NET member ignoring the case of its first letter and matching the rest exactly, so
    /// <c>.output</c> read <c>Output</c> and <c>.OUTPUT</c> read nothing.
    /// </summary>
    internal static string? Elsa3Member(string member) => Elsa3Members.FirstOrDefault(candidate =>
        candidate.Length == member.Length &&
        char.ToLowerInvariant(candidate[0]) == char.ToLowerInvariant(member[0]) &&
        candidate.AsSpan(1).SequenceEqual(member.AsSpan(1)));

    /// <summary>The argument names a rewritten read binds the capturing node's outputs under.</summary>
    internal static string InstanceIdArgument(string variableName) => $"{variableName}_{ChildWorkflowExecutionIdOutput}";

    internal static string StatusArgument(string variableName) => $"{variableName}_{StatusOutput}";

    /// <summary>
    /// Elsa 3's <c>SubStatus</c> from the dispatch's <c>Status</c> output: Completed is Finished, Cancelled is Cancelled, and
    /// Faulted and DispatchFailed are Faulted. The dispatch always waits, so Dispatched does not occur.
    /// </summary>
    internal static string SubStatus(string status) =>
        $"({status} === \"Completed\" ? \"Finished\" : {status} === \"Cancelled\" ? \"Cancelled\" : \"Faulted\")";

    /// <summary>
    /// The whole Elsa 3 value, rebuilt with Elsa 3's keys. A getter on its class serves each member's lower-case spelling
    /// (#6469), so a copy of the value reads it as Elsa 3 did while serialization and every key listing show only Elsa 3's keys.
    /// </summary>
    internal static string WholeValue(string output, string instanceId, string status) =>
        $"(new (class {{ WorkflowDefinitionVersionId = null; WorkflowInstanceId = {instanceId}; CorrelationId = null; Status = \"Finished\"; " +
        $"SubStatus = {SubStatus(status)}; Output = {output}; {LowerCaseSpellings} }}))";

    private static readonly string LowerCaseSpellings = string.Join(" ",
        Elsa3Members.Select(member => $"get {JsonNamingPolicy.CamelCase.ConvertName(member)}() {{ return this.{member}; }}"));

    private const string Holds = "which holds an Execute Workflow result. Elsa 4 captures the dispatch's Output into it";

    internal static string ProducerReadGuidance(string _) =>
        "This read needs more than the child's output: it uses WorkflowInstanceId, SubStatus or the whole result, which the converter rebuilds from the Execute Workflow activity's own outputs. " +
        "In Elsa 3, read only '.Output' of the variable in this place, or move the reading activity into the same container as the Execute Workflow activity and after it. Then run the migration again.";

    /// <summary>
    /// A read that needs the whole Elsa 3 result (the script holds it in a local, passes it on, or reads
    /// WorkflowInstanceId, Status or SubStatus) from an activity the export lists before the Execute Workflow node. The
    /// whole result is rebuilt from that node's own outputs, which only an activity listed after it can read. The
    /// usual cause is a script that keeps the whole result where it only needs <c>.Output</c>.
    /// </summary>
    internal static Elsa3ExpressionRewriteIssue WholeResultHeld(string variable, string node) => new(
        Elsa3ImportDiagnosticCodes.UnresolvableReferenceShape,
        $"This script uses the whole value of variable '{variable}', or a member of it other than Output: it keeps the value in a local variable, passes it on, or reads WorkflowInstanceId, Status or SubStatus. " +
        $"'{variable}' holds the result of Execute Workflow '{node}'. Elsa 3 stored a result object there (Output, WorkflowInstanceId, SubStatus and more); Elsa 4 stores only the child's output. " +
        $"A read of '.Output' written directly on the variable converts anywhere. Anything else is rebuilt from the outputs of '{node}' itself, " +
        $"which the conversion can hand only to an activity that comes after '{node}' in the export's list of activities of the same container; this activity comes before it there, whatever the connections say.",
        $"In Elsa 3, read the child's output directly from the variable at each place in this script, and run the migration again. " +
        "Before: 'const result = getAcmeChildResult(); return result.output.total;'. After: 'return getAcmeChildResult().output.total;'. " +
        "Keeping the Output part in a local is fine: 'const output = getAcmeChildResult().output;'. " +
        "Check: nothing changes in Elsa 3, both forms read the same value. " +
        "When the script really needs WorkflowInstanceId, Status or SubStatus, no change in this script converts it: " +
        $"read that member in a Run JavaScript activity added after '{node}' (a newly added activity is listed last), store it in a variable of its own, and read that variable here.");

    internal static Elsa3ExpressionRewriteIssue UnknownMember(string variable, string? member) => new(
        Elsa3ActivityDiagnosticCodes.OutputNotRepresentable,
        member is null
            ? $"JavaScript reads a computed member of variable '{variable}', {Holds}, and a computed member has no Elsa 4 counterpart."
            : $"JavaScript reads '{member}' of variable '{variable}', {Holds}. Elsa 3's result had no member '{member}': the read gave a value only after a child that suspended, when Elsa 3 set the variable to the child's bare output dictionary, so what the read means is ambiguous.",
        $"Read the child's output as .Output.<name>, or one of {string.Join(", ", Elsa3Members)} (the first letter in either case), with a literal member name in the Elsa 3 workflow, before import.");

    internal static Elsa3ExpressionRewriteIssue LiquidRead(string variable) => new(
        Elsa3ActivityDiagnosticCodes.OutputNotRepresentable,
        $"Liquid reads variable '{variable}', {Holds}; the Liquid conversion rewrites only .Output and .Output.<name>.",
        $"Read the child's output as Variables.{variable}.Output.<name>, or move the read into a JavaScript expression, in the Elsa 3 workflow before import.");

    internal static Elsa3ExpressionRewriteIssue LiquidOutputRoot(string node) => new(
        Elsa3ActivityDiagnosticCodes.OutputNotRepresentable,
        $"Liquid reads Execute Workflow '{node}''s result through the Output root; Elsa 4 cannot rebuild Elsa 3's result there.",
        "Capture the result into a variable and read Variables.<variable>.Output.<name> in the Elsa 3 workflow, before import.");

    internal static Elsa3ExpressionRewriteIssue ComputedRead(IReadOnlyList<string> variables) => new(
        Elsa3ActivityDiagnosticCodes.OutputNotRepresentable,
        $"JavaScript reads variables by a computed name, and {string.Join(", ", variables.Select(name => $"'{name}'"))} holds an Execute Workflow result. " +
        "Elsa 4 serves a computed read by a run-time lookup, which would read the dispatch's Output instead of Elsa 3's result.",
        $"Read {string.Join(", ", variables.Select(name => $"getVariable('{name}')"))} by its literal name in the Elsa 3 workflow, before import.");

    internal static (string Message, string Guidance) OtherWriter(string variable, string writer) => (
        $"Variable '{variable}' holds an Execute Workflow result, whose reads convert to the dispatch's Output, but {writer} also writes it, so its reads would see two shapes.",
        $"Capture the Execute Workflow result into a variable that nothing else writes, and remove {writer} or point it at another variable, in the Elsa 3 workflow before import.");

    internal static (string Message, string Guidance) NotAVariable(string memoryId) => (
        $"Execute Workflow stores its Result under id '{memoryId}', which is not the id of a variable the workflow declares. The converter rewrites reads of that result to the child's output only when the result is stored in a workflow variable.",
        "In Elsa 3, select a variable that the workflow itself declares for the Result output of the Execute Workflow activity, and run the migration again.");
}
