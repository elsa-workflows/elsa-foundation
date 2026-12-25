using Elsa.Activities.Switch.Models;
using Elsa.Workflows.Design.Core.Models;
using Elsa.Workflows.Runtime.Core.Constants;
using SwitchActivity = Elsa.Activities.Switch.Activities.Switch;

namespace Elsa.Activities.Switch.Internal;

/// <summary>
/// Shared <c>Switch</c> case rules so the design-time validator, the compile-time structure handler, and
/// the activity agree on ordinal label uniqueness, case identity and refused activation-only bindings.
/// </summary>
internal static class SwitchCaseRules
{
    /// <summary>The outcome that a case selects: its label, or Done when that is blank, as for a connection without a port.</summary>
    public static string OutcomeOf(string label) => string.IsNullOrWhiteSpace(label) ? ActivityOutcomes.Done : label;

    public static IEnumerable<string> StructureErrors(ActivityNode activity, SwitchAuthoredStructure structure)
    {
        if (structure.MatchesAny && structure.Cases.Any(item => item.Activity is not null)
            && structure.Cases.Any(item => OutcomeOf(item.Match) == ActivityOutcomes.Done))
            yield return "A MatchAny Switch with case activities cannot use the reserved case label 'Done' or a blank one. Choose another label.";
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in structure.Cases)
        {
            if (string.IsNullOrWhiteSpace(item.CaseId) || !ids.Add(item.CaseId))
                yield return "Each Switch case requires a unique, non-empty case identity.";
            if (string.Equals(item.Condition?.Value?.ExpressionType, "Secret", StringComparison.OrdinalIgnoreCase))
                yield return "Switch conditions cannot resolve activation-only Secret references.";
        }
        if (structure.Cases.Any(item => item.Condition is null) && activity.Inputs.Any(input =>
                input.ReferenceKey == nameof(SwitchActivity.Value) && string.Equals(input.Value?.ExpressionType, "Secret", StringComparison.OrdinalIgnoreCase)))
            yield return "The Value of a Switch cannot be an activation-only Secret reference. Bind another value, or give each case a condition.";
    }

    /// <summary>
    /// Returns each match value that appears on more than one case, in first-seen order. Empty when every
    /// case has a unique match value.
    /// </summary>
    public static IEnumerable<string> DuplicateMatches(IEnumerable<string> matchValues) =>
        matchValues
            .GroupBy(match => match, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key);
}
