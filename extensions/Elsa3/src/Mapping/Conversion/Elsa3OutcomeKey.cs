using Elsa.Activities.Design.Core.Models;
using Elsa3.Models;

namespace Elsa3.Mapping.Conversion;

/// <summary>
/// How an Elsa 3 outcome name becomes a reusable activity's contract outcome (plan D-4 to D-7, data-model §7a): the
/// name is kept verbatim, so caller ports keep their Elsa 3 names; the reference key is the same string, except that
/// Elsa 3 <c>Done</c> becomes Elsa 4's natural outcome key <c>done</c>.
/// </summary>
internal static class Elsa3OutcomeKey
{
    public const string Done = "Done";
    public const string DoneKey = "done";

    public static string ReferenceKey(string elsa3Outcome) =>
        StringComparer.Ordinal.Equals(elsa3Outcome, Done) ? DoneKey : elsa3Outcome;

    /// <summary>
    /// Assembles a reusable workflow's boundary outcomes from the outcomes its Complete/End nodes name, reporting the
    /// D-4 key collision, undeclared outcomes (D-6) and unreached declared outcomes (D-7).
    /// </summary>
    public static IReadOnlyList<ActivityOutcomeContract> Assemble(Elsa3ConversionPlan plan)
    {
        var named = plan.CompleteOutcomes;
        // 'Done' is always declared (D-5) under key 'done', so an Elsa 3 outcome spelled 'done' collides with it.
        foreach (var (_, nodeId, path) in named.Where(item => item.Outcome == DoneKey))
        {
            plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(
                plan,
                Elsa3MigrationDiagnosticSeverity.Error,
                Elsa3ActivityDiagnosticCodes.UnsupportedMode,
                $"Complete node '{nodeId}' ends with an outcome named 'done'. The converted activity always has the outcome 'Done', and Elsa 4 keeps both under the same key, 'done', so it cannot tell the two apart.",
                "In Elsa 3, rename the outcome (to 'Completed', for example), change every workflow that has a connection from 'done' on this activity to the new name, and run the migration again.",
                path,
                new Dictionary<string, string> { ["ActivityNodeId"] = nodeId }));
        }

        var declared = (plan.Definition.Outcomes ?? []).ToHashSet(StringComparer.Ordinal);
        foreach (var (outcome, nodeId, path) in named.Where(item => item.Outcome != Done && !declared.Contains(item.Outcome)))
        {
            plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(
                plan,
                Elsa3MigrationDiagnosticSeverity.Warning,
                Elsa3ActivityDiagnosticCodes.OutcomeUndeclared,
                $"Complete node '{nodeId}' completes with outcome '{outcome}', which the workflow's list of outcomes does not name. The converted activity declares it, so a workflow that uses this activity gets a connection point for '{outcome}'.",
                $"No action is needed for this workflow. Check the workflows that use it: connect something to '{outcome}' where they should react to it. To keep both sides the same, add '{outcome}' to the outcomes of the Elsa 3 workflow.",
                path,
                new Dictionary<string, string> { ["ActivityNodeId"] = nodeId }));
        }

        var reached = named.Select(item => item.Outcome).ToHashSet(StringComparer.Ordinal);
        foreach (var outcome in declared.Where(outcome => outcome != Done && !reached.Contains(outcome)).Order(StringComparer.Ordinal))
        {
            plan.Diagnostics.Add(Elsa3ConversionDiagnostics.ForDefinition(
                plan,
                Elsa3MigrationDiagnosticSeverity.Warning,
                Elsa3ActivityDiagnosticCodes.OutcomeUnreached,
                $"The workflow declares outcome '{outcome}', but no Complete completes with it; so the workflow can never end with it. The converted activity leaves it out, and a workflow that uses this activity gets no connection point for it.",
                $"No action is needed when the outcome is a leftover. To keep it: in Elsa 3, add a Complete with outcome '{outcome}' where the workflow should end with it, and run the migration again. Otherwise remove '{outcome}' from the workflow's outcomes.",
                "$.outcomes"));
        }

        return reached.Append(Done)
            .Distinct(StringComparer.Ordinal)
            .Select(outcome => new ActivityOutcomeContract(ReferenceKey(outcome), outcome, true))
            .DistinctBy(contract => contract.ReferenceKey, StringComparer.Ordinal)
            .OrderBy(contract => contract.ReferenceKey, StringComparer.Ordinal)
            .ToArray();
    }
}
