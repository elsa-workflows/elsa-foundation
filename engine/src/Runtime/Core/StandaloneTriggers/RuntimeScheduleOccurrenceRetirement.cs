namespace Elsa.Workflows.Runtime.Core.StandaloneTriggers;

/// <summary>An accepted occurrence whose exact workflow engine birth has been acknowledged.</summary>
internal sealed record RuntimeScheduleMaterializedOccurrence(RuntimeScheduleOccurrence Occurrence, string ActorReference,
    RuntimeScheduleOccurrenceCursor Cursor);

/// <summary>Releases executable pins after a trusted physical retirement proof.</summary>
internal interface IRuntimeScheduleOccurrenceRetirementStore
{
    /// <summary>Reads one bounded page of materialized, still pinned occurrences. Restart each pass with a null cursor.</summary>
    ValueTask<IReadOnlyList<RuntimeScheduleMaterializedOccurrence>> ListMaterializedAsync(TriggerScope scope,
        RuntimeScheduleOccurrenceCursor? after, int limit, CancellationToken cancellationToken = default);

    /// <summary>Reads the inclusive end of a retirement pass, or null when there are no materialized pins.</summary>
    ValueTask<RuntimeScheduleOccurrenceCursor?> ReadMaterializedTailAsync(TriggerScope scope,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    /// <summary>Reads a page of materialized pins through the end captured at the start of this pass.</summary>
    ValueTask<IReadOnlyList<RuntimeScheduleMaterializedOccurrence>> ListMaterializedAsync(TriggerScope scope,
        RuntimeScheduleOccurrenceCursor? after, RuntimeScheduleOccurrenceCursor through, int limit,
        CancellationToken cancellationToken = default) => throw new NotSupportedException();

    /// <summary>Removes the pin and scrubs the accepted start when its exact physical retirement is confirmed.</summary>
    /// <param name="occurrence">The immutable accepted occurrence.</param>
    /// <param name="actorReference">The exact materialized actor reference.</param>
    /// <param name="confirmRetired">The bound provider's proof of irreversible retirement and release of dependent work.</param>
    /// <param name="cancellationToken">Cancellation for the current attempt.</param>
    ValueTask<bool> TryRetireAsync(RuntimeScheduleOccurrence occurrence, string actorReference,
        Func<RuntimeScheduleOccurrence, string, CancellationToken, ValueTask<bool>> confirmRetired,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes up to <paramref name="limit"/> receipts that <see cref="TryRetireAsync"/> wrote before <paramref name="retiredBefore"/>, oldest first,
    /// and returns how many. A receipt answers a repeated delivery of its occurrence, so keep it for longer than a delivery can repeat.
    /// </summary>
    ValueTask<int> DeleteRetiredAsync(TriggerScope scope, DateTimeOffset retiredBefore, int limit, CancellationToken cancellationToken = default);
}
