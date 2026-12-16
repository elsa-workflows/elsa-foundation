namespace Elsa.Workflows.Runtime.Core.Models;

internal static class PreparedStandaloneWaitCohort
{
    internal static bool HasEmptyWaitObservation(RuntimeIngressWaitCandidate candidate) =>
        candidate.ObservedWaits is { Count: 0 };

    internal static bool HasVerifiedEmptyWaits(RuntimePostCommitOutboxItem item) =>
        item.StandaloneIngress is not null &&
        item.SubscriptionDelivery?.WaitDelivery is { Recipients.Count: 0, Candidate.ObservedWaits.Count: 0 };
}
