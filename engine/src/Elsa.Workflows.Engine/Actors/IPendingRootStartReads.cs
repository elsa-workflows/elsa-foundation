using Elsa.Actors.Admissions;
using Elsa.Actors.Core;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>What is known of a workflow before its first turn.</summary>
internal sealed record PendingRootStartHeader(string Reference, string Type, string TypeData);

/// <summary>Lists the workflows whose start was accepted and whose first turn has not committed. The list of workflows does not show them yet.</summary>
internal interface IPendingRootStartReads
{
    ValueTask<IReadOnlyList<PendingRootStartHeader>> ReadPendingStartsAsync(BoundScope scope, string? after, int limit, CancellationToken token);
}
