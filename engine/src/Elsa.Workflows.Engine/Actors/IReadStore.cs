using Elsa.Actors.Admissions;
using Elsa.Workflows.Engine.Core;

namespace Elsa.Workflows.Engine.Actors;

/// <summary>
/// The engine provider supplies actor reads and workflow projections through one store.
/// </summary>
internal interface IReadStore
{
    Task<Elsa.Actors.Core.ActorStatus?> ReadStatusAsync(string tenant, string reference, CancellationToken token);

    Task<string?> ReadStartFingerprintAsync(string tenant, string reference, CancellationToken token);

    ActorReads OpenActorReads(Elsa.Actors.Durable.FoundationReadCursor cursor, int pageSize);

    /// <summary>
    /// The first <paramref name="limit"/> workflows after the reference <paramref name="after"/>, in the order of the references, whose start was
    /// accepted and whose first turn has not committed.
    /// </summary>
    Task<IReadOnlyList<PendingRootStartHeader>> ReadPendingStartsAsync(string tenant, string? after, int limit, CancellationToken token);

    /// <summary>The output of a workflow that ended at <paramref name="endedAt"/>, or null.</summary>
    /// <param name="includeValues">Whether to read the values too. They can be large.</param>
    Task<ActorTerminalOutput?> ReadTerminalOutputAsync(string tenant, string reference, long endedAt, bool includeValues, CancellationToken token);

    /// <summary>What the activities of a workflow did, or null when there is no such workflow.</summary>
    Task<ActorPlaybackPage?> ReadPlaybackAsync(string tenant, string reference, ActorPlaybackQuery query, CancellationToken token);

    /// <summary>The values that one activity execution recorded, in the order in which the workflow wrote them.</summary>
    Task<RecordedValueList> ListRecordedValuesAsync(string tenant, string reference, string activityExecution, CancellationToken token);
}

/// <summary>What an activity execution recorded, with the time after which each payload may not be read any more.</summary>
internal sealed record RecordedValueList(IReadOnlyList<(ActorRecordedValue Value, long? ExpiresAt)> Rows, long AsOf);
