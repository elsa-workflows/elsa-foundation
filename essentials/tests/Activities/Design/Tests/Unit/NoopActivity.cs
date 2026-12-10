using Legacy = Elsa.Activities.Runtime.Core.Models;

namespace Elsa.Activities.Design.Tests.Unit;

/// <summary>
/// Minimal <see cref="Runtime.Core.Contracts.IActivity"/> used as a CLR-load target in the factory tests —
/// top-level (not nested) so it resolves as a normal CLR activity type.
/// </summary>
public sealed class NoopActivity : Runtime.Core.Contracts.IActivity
{
    public ValueTask<Legacy.ActivityTransition> ExecuteAsync(Legacy.ActivityExecutionContext context) =>
        ValueTask.FromResult<Legacy.ActivityTransition>(Legacy.ActivityTransition.Complete(Legacy.ActivityUnit.Value));
}
