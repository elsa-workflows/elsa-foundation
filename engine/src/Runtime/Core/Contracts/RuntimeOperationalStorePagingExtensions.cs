using Elsa.Workflows.Runtime.Core.Models;

namespace Elsa.Workflows.Runtime.Core.Contracts;

/// <summary>Explicit complete traversals for commands whose business semantics require every matching record.</summary>
internal static class RuntimeOperationalStorePagingExtensions
{
    public static async ValueTask<IReadOnlyList<RecurringTriggerSchedule>> ListAllByActivationAsync(
        this IRecurringTriggerScheduleStore store,
        string activationId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        var schedules = new List<RecurringTriggerSchedule>();
        string? continuationToken = null;
        do
        {
            var page = await store.ListByActivationPageAsync(
                new RecurringTriggerScheduleActivationPageQuery(
                    activationId,
                    RuntimeStorePageRequest.MaximumLimit,
                    continuationToken),
                cancellationToken);
            schedules.AddRange(page.Items);
            continuationToken = page.NextContinuationToken;
        } while (continuationToken is not null);

        return schedules;
    }
}
