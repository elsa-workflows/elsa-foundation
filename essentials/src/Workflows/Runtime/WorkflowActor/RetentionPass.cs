using Kernel.Foundation.Contracts;

namespace Kernel.WorkflowActor;

/// <param name="Last">The actor offered last, or null when the page has none whose window has passed. The list is oldest first, so none follows either.</param>
internal sealed record RetentionPage(PageToken? Next, int Examined, int Accepted, int Duplicates, ActorRef? Last);

/// <summary>
/// Proposes retention deletes from one page of ended actors, oldest first. The owner decides eligibility when it delivers each command.
/// <paramref name="waitUntilDeleted"/> receives the actors of each group that an owner will delete.
/// </summary>
internal sealed class RetentionPass(IActorReads reads, string actorType, Func<ActorHeader, TimeSpan?> retentionWindow,
    Func<BoundScope, ActorRef, string, CancellationToken, ValueTask<Admission>> admitDelete,
    Func<BoundScope, IReadOnlyList<ActorRef>, CancellationToken, Task> waitUntilDeleted)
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
            var outcomes = await Task.WhenAll(group.Select(view => OfferAsync(scope, view, cancellationToken)));
            accepted += outcomes.Count(outcome => outcome is AdmissionOutcome.Accepted);
            duplicates += outcomes.Count(outcome => outcome is AdmissionOutcome.Duplicate);
            var offered = group.Where((_, index) => outcomes[index] is not AdmissionOutcome.Refused).Select(view => view.Header.Ref).ToArray();
            if (offered.Length > 0) await waitUntilDeleted(scope, offered, cancellationToken);
        }

        // An interrupted pass never returns a continuation. Its successful admissions can be replayed.
        cancellationToken.ThrowIfCancellationRequested();
        return new(page.Next, page.Items.Count, accepted, duplicates, due.LastOrDefault()?.Header.Ref);
    }

    private async Task<AdmissionOutcome> OfferAsync(BoundScope scope, ActorView view, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var admission = await admitDelete(scope, view.Header.Ref, view.Selection!, cancellationToken);
        return admission switch
        {
            { Outcome: AdmissionOutcome.Accepted or AdmissionOutcome.Duplicate, Actor: var exact } when exact == view.Header.Ref => admission.Outcome,
            // A new sweep can reconsider a changed actor from its current projected header.
            { Outcome: AdmissionOutcome.Refused, Reason: RefusalReason.StaleSelection or RefusalReason.TargetMismatch } => admission.Outcome,
            _ => throw new InvalidOperationException($"Retention admission did not settle the candidate ({admission.Outcome}, {admission.Reason}).")
        };
    }

    private bool IsDue(BoundScope scope, ActorStatus status, ActorView view, long now) =>
        view.Header is var header && header.Tenant == scope.Tenant && header.Type == actorType && view.Park is null &&
        header.Status == status && header.EndedAt is { } endedAt && view.Selection is { Length: > 0 } &&
        retentionWindow(header) is { Ticks: >= 0 } window && ((decimal)now - endedAt) * TimeSpan.TicksPerMillisecond >= window.Ticks;
}
