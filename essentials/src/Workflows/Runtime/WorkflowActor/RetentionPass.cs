using Kernel.Foundation.Contracts;

namespace Kernel.WorkflowActor;

/// <param name="Last">The actor offered last, or null when the page has none whose window has passed. The list is oldest first, so none follows either.</param>
internal sealed record RetentionPage(PageToken? Next, int Examined, int Accepted, int Duplicates, ActorRef? Last);

/// <summary>
/// Proposes retention deletes from one page of ended actors, oldest first. The owner decides eligibility when it delivers each command.
/// <paramref name="waitUntilDeleted"/> receives the last actor of each group of offers.
/// </summary>
internal sealed class RetentionPass(IActorReads reads, string actorType, Func<ActorHeader, TimeSpan?> retentionWindow,
    Func<BoundScope, ActorRef, string, CancellationToken, ValueTask<Admission>> admitDelete,
    Func<BoundScope, ActorRef, CancellationToken, Task> waitUntilDeleted)
{
    // An owner works through one queue, and a delete holds it for about 4 ms on PostgreSQL. Callers wait behind at most one group.
    private const int GroupSize = 8;

    internal async ValueTask<RetentionPage> RunAsync(BoundScope scope, ActorStatus status, PageToken? from = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        cancellationToken.ThrowIfCancellationRequested();
        var page = await reads.ListAsync(scope, new(actorType, status, Parked: false, Order: ActorListOrder.OldestFirst), from, cancellationToken);
        if (page.Next is { } next && next == from)
            throw new InvalidOperationException("The retention list returned the same continuation.");

        var due = page.Items.Where(view => IsDue(scope, status, view, page.AsOf)).ToArray();
        var accepted = 0;
        var duplicates = 0;
        foreach (var group in due.Chunk(GroupSize))
        {
            await Parallel.ForEachAsync(group, new ParallelOptions { MaxDegreeOfParallelism = GroupSize, CancellationToken = cancellationToken },
                async (view, token) =>
                {
                    var admission = await admitDelete(scope, view.Header.Ref, view.Selection!, token);
                    switch (admission)
                    {
                        case { Outcome: AdmissionOutcome.Accepted, Actor: var exact } when exact == view.Header.Ref:
                            Interlocked.Increment(ref accepted);
                            break;
                        case { Outcome: AdmissionOutcome.Duplicate, Actor: var exact } when exact == view.Header.Ref:
                            Interlocked.Increment(ref duplicates);
                            break;
                        case { Outcome: AdmissionOutcome.Refused, Reason: RefusalReason.StaleSelection or RefusalReason.TargetMismatch }:
                            // A new sweep can reconsider a changed actor from its current projected header.
                            break;
                        default:
                            throw new InvalidOperationException($"Retention admission did not settle the candidate ({admission.Outcome}, {admission.Reason}).");
                    }
                });
            await waitUntilDeleted(scope, group[^1].Header.Ref, cancellationToken);
        }

        // An interrupted pass never returns a continuation. Its successful admissions can be replayed.
        cancellationToken.ThrowIfCancellationRequested();
        return new(page.Next, page.Items.Count, accepted, duplicates, due.LastOrDefault()?.Header.Ref);
    }

    private bool IsDue(BoundScope scope, ActorStatus status, ActorView view, long now) =>
        view.Header is var header && header.Tenant == scope.Tenant && header.Type == actorType && view.Park is null &&
        header.Status == status && header.EndedAt is { } endedAt && view.Selection is { Length: > 0 } &&
        retentionWindow(header) is { Ticks: >= 0 } window && ((decimal)now - endedAt) * TimeSpan.TicksPerMillisecond >= window.Ticks;
}
