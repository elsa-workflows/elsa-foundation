using Elsa.Activities.ControlFlow.Exceptions;
using Elsa.Activities.Switch.Models;
using Elsa.Workflows.Runtime.Core.Models;
using SwitchActivity = Elsa.Activities.Switch.Activities.Switch;

namespace Elsa.Activities.Switch.Internal;

/// <summary>
/// Validates the pinned structure and matches its branch references against the executable child slots
/// before the input materialization policy reads the ordered cases.
/// </summary>
internal sealed class SwitchNavigator
{
    private SwitchNavigator(IReadOnlyList<SwitchCase> cases, bool matchesAny)
    {
        Cases = cases;
        MatchesAny = matchesAny;
    }

    public IReadOnlyList<SwitchCase> Cases { get; }

    /// <summary>Whether the Switch selects every matching case (<see cref="SwitchModes.MatchAny"/>).</summary>
    public bool MatchesAny { get; }

    public static SwitchNavigator From(ExecutableNode executableNode)
    {
        ArgumentNullException.ThrowIfNull(executableNode);

        if (executableNode.ChildSlots.Count == 0 && executableNode.Structure is null)
            return new SwitchNavigator([], false);

        var version = executableNode.Structure?.SchemaVersion ?? SwitchActivity.StructureSchemaVersion;
        if (version != SwitchActivity.StructureSchemaVersion && version != SwitchActivity.LegacyStructureSchemaVersion)
            throw Fail($"Switch structure schema '{version}' is not supported.");
        var structure = ExecutableStructureReader.ReadStructure<SwitchExecutableStructure>(
            executableNode, "Switch", SwitchActivity.StructureKind, version, Fail);
        if (version == SwitchActivity.LegacyStructureSchemaVersion && structure.Cases.Any(item => item.ConditionInputKey is not null))
            throw Fail("A legacy Switch cannot contain predicate inputs.");
        var conditionKeys = structure.Cases.Where(item => item.ConditionInputKey is not null).Select(item => item.ConditionInputKey!).ToArray();
        if (conditionKeys.Any(string.IsNullOrWhiteSpace) || conditionKeys.Distinct(StringComparer.Ordinal).Count() != conditionKeys.Length)
            throw Fail("Switch contains missing or duplicate condition input identities.");
        if (conditionKeys.Any(key => executableNode.ActivityContract?.Inputs.GetValueOrDefault(key) is not { IsStructureInput: true }))
            throw Fail("Switch condition input is not declared by its pinned structure-input contract.");

        var duplicateMatch = SwitchCaseRules.DuplicateMatches(structure.Cases.Select(@case => @case.Match)).FirstOrDefault();
        if (duplicateMatch is not null)
            throw new ControlFlowExecutionException($"Switch executable node '{executableNode.ExecutableNodeId}' structure contains duplicate case '{duplicateMatch}'.");

        var cases = structure.Cases
            .Select(@case => new SwitchCase(@case.Match, MatchBranch(
                executableNode,
                $"case '{@case.Match}'",
                @case.Activity,
                SwitchActivity.CaseSlotName(@case.Match)), @case.ConditionInputKey))
            .ToArray();

        var @default = MatchBranch(
            executableNode,
            "default",
            structure.Default,
            SwitchActivity.DefaultSlotName);

        if (structure.Mode is { } mode && mode != SwitchModes.MatchAny)
            throw Fail($"Unknown Switch mode '{mode}'.");
        if (structure.MatchesAny && cases.Any(item => item.Branch is not null) && cases.Any(item => item.Match == "Done"))
            throw Fail("A MatchAny Switch with case activities cannot use the reserved case label 'Done'. Choose another label.");
        if (@default is not null && cases.Any(item => item.Branch?.ExecutableNodeId == @default.ExecutableNodeId))
            throw Fail("Switch default and case branches must have distinct node identities.");

        var branches = new HashSet<string>(StringComparer.Ordinal);
        foreach (var item in cases)
            if (item.Branch is { } branch && !branches.Add(branch.ExecutableNodeId))
                throw Fail($"Switch structure references branch node '{branch.ExecutableNodeId}' from more than one case.");

        return new SwitchNavigator(cases, structure.MatchesAny);
    }

    private static ExecutableNode? MatchBranch(
        ExecutableNode executableNode,
        string branchName,
        string? structureNodeId,
        string slotName)
    {
        var slotChild = ExecutableStructureReader.ResolveSingleSlotChild(executableNode, slotName, "Switch", "branch", Fail);
        return ExecutableStructureReader.MatchSingleSlotChild(
            executableNode, "Switch", slotName, "branch", $"{branchName} branch", structureNodeId, slotChild, Fail);
    }

    private static ControlFlowExecutionException Fail(string message, Exception? inner = null) =>
        inner is null ? new(message) : new(message, inner);

    internal sealed record SwitchCase(string Match, ExecutableNode? Branch, string? ConditionInputKey = null);
}

