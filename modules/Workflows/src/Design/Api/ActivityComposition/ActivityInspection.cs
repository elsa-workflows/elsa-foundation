using Elsa.Activities.Composition;
using Elsa.Workflows.Design.Core.Composition;
using Elsa.Workflows.Design.Core.Models;

namespace Elsa.Workflows.Design.Api.ActivityComposition;

internal sealed record InspectActivityRequest(ActivityNode? Activity);
internal sealed record InspectionClaim(string Provider, string Answer, string Reason);
internal sealed record InspectionStep(string? NodeId, string? Type, string? Version, string? Slot, int Depth,
    string Answer, string Reason, bool Conflict, IReadOnlyList<InspectionClaim> Claims);
internal sealed record InspectedCharacteristic(string Key, string Name, string Description, string Answer,
    bool HasConflict, IReadOnlyList<InspectionStep> Steps);

/// <summary>Send the participating occurrences once per characteristic. Exclude inputs and host configuration.</summary>
internal sealed record InspectActivityResponse(IReadOnlyList<InspectedCharacteristic> Characteristics)
{
    public static InspectActivityResponse From(Inspection report, IReadOnlyList<BooleanCharacteristic> definitions) =>
        new(definitions.Select(definition =>
        {
            var assessment = report.Results[definition.Key];
            return new InspectedCharacteristic(definition.Key, definition.DisplayName, definition.Description,
                assessment.Effective.ToString(), assessment.HasConflict, Steps(report, definition.Key, 0).ToArray());
        }).ToArray());

    private static IEnumerable<InspectionStep> Steps(Inspection node, string key, int depth)
    {
        var result = node.Results[key];
        var local = result.Evidence.Where(item => item.Path == node.Path).ToArray();
        var reasons = local.Select(item => item.Fact.Reason).Prepend(result.Intrinsic.Reason).Distinct();
        yield return new(node.NodeId, node.Activity?.TypeKey, node.Activity?.Version, node.Slot, depth,
            result.Intrinsic.Value.ToString(), string.Join(" ", reasons), local.Any(item => item.Conflict),
            result.Claims.Select(claim => new InspectionClaim(claim.Provider, claim.Fact.Value.ToString(), claim.Fact.Reason)).ToArray());
        foreach (var child in node.Children)
        foreach (var step in Steps(child, key, depth + 1))
            yield return step;
    }
}
