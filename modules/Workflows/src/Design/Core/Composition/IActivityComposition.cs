using Elsa.Activities.Composition;
using Elsa.Workflows.Design.Core.Composition;
using Elsa.Workflows.Design.Core.Models;

namespace Elsa.Workflows.Design.Composition;

/// <summary>Scoped authoring service. An inspection never activates activities or evaluates user expressions.</summary>
public interface IActivityComposition
{
    IReadOnlyList<BooleanCharacteristic> Definitions { get; }
    IReadOnlyList<RejectedDeclaration> Rejected { get; }
    Task<Inspection> InspectAsync(ActivityNode root, CancellationToken cancellationToken = default);
}
