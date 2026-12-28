using Elsa.Actors.Storage;
using Elsa.Workflows.Engine.Durable;

namespace Elsa.Workflows.Engine.Commit;

/// <summary>What a commit that failed means for the worker that offered it.</summary>
internal enum CommitFailure
{
    /// <summary>The store rolled the whole batch back because its time had passed. The worker forgets what it holds in memory and reads it again; nothing is parked.</summary>
    Expired,

    /// <summary>It did not happen and may be offered again as it is.</summary>
    Retry,

    /// <summary>It did not happen and is not offered again as it is. What follows is the caller's decision.</summary>
    Refused,

    /// <summary>Nobody knows whether it happened, or the worker's memory may be behind the store. The worker forgets what it holds and takes its partitions again.</summary>
    Unknown
}

/// <summary>
/// Decides what a failed commit means, from what the store threw and the turns of the batch.
/// It keeps one thing: the rows whose shape the store has refused once. The first such refusal can come from memory that
/// is behind the store, so the worker reads again; the same row refused again at the same revision is refused for what
/// it is, and would otherwise be offered without end. That memory lives as long as the worker. It takes no lock: the
/// worker makes one commit of the memory it holds at a time, in its pass or in a drain (of a stand-down or of a host
/// that stops), which runs only when no commit is in flight.
/// </summary>
internal sealed class FailedCommits
{
    private const int RememberedRows = 4096;
    private readonly HashSet<(string Instance, long Creation, long Revision)> _shapeRefused = [];

    /// <summary>Whether the store answered that the commit did not happen. After any other failure the outcome is not known.</summary>
    public static bool Answered(Exception error) => error is StoreException { Failure: not Failure.Unknown } or StoreShapeRefusal;

    /// <summary>
    /// What the failure of a commit of these turns means. It remembers a refused shape, so it is only asked about a
    /// commit of the memory the worker still holds: an answer about memory that was reset meanwhile is not judged.
    /// </summary>
    public CommitFailure Judge(Exception error, List<TurnOutcome> units)
    {
        switch (error)
        {
            case StoreException { Failure: Failure.WindowExpired }:
                return CommitFailure.Expired;
            // A counted step of an event catch-up is not offered again in place: its attempt is counted first.
            case StoreException { Failure: Failure.Transient } when !units.Exists(unit => unit.FoundationCatchUpStep is not null):
                return CommitFailure.Retry;
            case StoreException { Failure: not Failure.Unknown }:
                return CommitFailure.Refused;
            case StoreShapeRefusal:
                var refused = units.Where(unit => unit.Row is not null)
                    .Select(unit => (unit.Instance, unit.Row!.Creation, unit.Row.Revision)).ToList();
                if (refused.Exists(_shapeRefused.Contains)) return CommitFailure.Refused;
                if (_shapeRefused.Count > RememberedRows) _shapeRefused.Clear();
                _shapeRefused.UnionWith(refused);
                return CommitFailure.Unknown;
            default:
                return CommitFailure.Unknown;
        }
    }
}
