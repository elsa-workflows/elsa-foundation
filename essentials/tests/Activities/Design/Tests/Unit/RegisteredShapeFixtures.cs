using Elsa.Activities.Runtime.Core.Attributes;
using Elsa.Activities.Runtime.Core.Models;

namespace Fixture;

[Activity("Fixture.VersionedResult")]
[Version("1.0.0")]
public sealed class VersionedResult : Activity<TimeSpan>
{
    protected override ValueTask<ActivityTransition<TimeSpan>> ExecuteAsync(ActivityExecutionContext context) =>
        throw new InvalidOperationException("Result shape discovery cannot execute activities.");
}

[Activity("Fixture.VersionedResult")]
[Version("2.0.0")]
public sealed class VersionedResultV2 : Activity<int>
{
    protected override ValueTask<ActivityTransition<int>> ExecuteAsync(ActivityExecutionContext context) =>
        throw new InvalidOperationException("Result shape discovery cannot execute activities.");
}
