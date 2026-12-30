using Elsa.Activities.Design.Core.Contracts;
using Elsa.Activities.Design.Persistence.Core.Entities;

namespace Elsa.Activities.Design.Persistence.Core.Contracts;

/// <summary>
/// The only write to an activity version after it was created: it replaces the presentation, which is the inputs, outputs and
/// design facets as another build of the same activity version describes them. The contract hash stays.
/// </summary>
public interface IRefreshActivityDefinitionVersionCommand
{
    /// <summary>
    /// Writes the presentation of <paramref name="incoming"/> to the row of <paramref name="stored"/>, unless another host
    /// changed that row since it was read. Either way <paramref name="stored"/> then holds what the row holds.
    /// </summary>
    /// <returns>Whether the row was written.</returns>
    /// <exception cref="InvalidOperationException">The two versions have different contract hashes.</exception>
    Task<bool> ExecuteAsync(ActivityDefinitionVersion stored, IActivityDefinitionVersion incoming, CancellationToken cancellationToken = default);
}
