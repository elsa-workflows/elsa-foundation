using Elsa.Activities.Composition;
using Elsa.Workflows.Design.Composition;
using Elsa.Workflows.Design.Core.Composition;
using Elsa.Workflows.Design.Core.Models;

namespace Elsa.Workflows.Design.Api.Tests.Support;

internal sealed class InspectionFixture : IActivityComposition
{
    public IReadOnlyList<BooleanCharacteristic> Definitions => [new MaySuspend()];
    public IReadOnlyList<RejectedDeclaration> Rejected => [];

    public Task<Inspection> InspectAsync(ActivityNode root, CancellationToken cancellationToken = default)
    {
        var fact = new Fact(Answer.Yes, "Waits for a timer.");
        var result = new Assessment(MaySuspend.Id, fact, Answer.Yes, [new(root.NodeId, fact)], [new("Example", fact)]);
        return Task.FromResult(new Inspection(root.NodeId, new("Timer", "1.0.0"),
            new Dictionary<string, Assessment> { [MaySuspend.Id] = result }, []) { NodeId = root.NodeId });
    }
}
