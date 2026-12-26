using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Actors;
using Microsoft.EntityFrameworkCore;
using StoredMessage = Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities.MessageEntity;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Reads what callers sent to a workflow, before its owner takes it.</summary>
internal static class AdmissionReads
{
    internal static Task<CreationAddress?> ResolveAsync(this RootAdmission admission, string tenant, string reference, CancellationToken token) =>
        admission.Store.RunAsync((store, ct) => store.Engine.Set<RootBirthEntity>().Where(birth => birth.Tenant == tenant && birth.Reference == reference)
            .Select(birth => new CreationAddress(birth.Actor, birth.Creation)).SingleOrDefaultAsync(ct), token, readOnly: true);

    internal static Task<Message?> ReadPendingCreatorAsync(this RootAdmission admission, string tenant, string reference, CancellationToken token) =>
        admission.Store.RunAsync((store, ct) => CreatorRows.ReadPendingAsync(store.Engine, tenant, reference, ct), token, readOnly: true);

    /// <summary>The messages and the schedule controls that wait for a workflow, in order of arrival.</summary>
    internal static async Task<IReadOnlyList<Message>> ReadPendingDirectAsync(this RootAdmission admission, string tenant, string reference,
        CancellationToken token) =>
        [.. (await ReadPendingAsync(admission, tenant, reference, token)).Where(row => !IsOperator(row))
            .Select(row => DirectRows.Decode(row, reference, replies: true, liveEventWaits: true, scheduleControls: true, authoredEvents: true, publicEvents: true))];

    /// <summary>The first operator command that waits for a workflow and may run now, or null.</summary>
    internal static async Task<Message?> ReadDueRootOperatorAsync(this RootAdmission admission, string tenant, string reference, CancellationToken token)
    {
        var now = await admission.ReadTimeAsync(token);
        var row = (await ReadPendingAsync(admission, tenant, reference, token)).FirstOrDefault(row => IsOperator(row) && row.Due <= now);
        return row is null ? null : OperatorRows.Decode(row, reference);
    }

    private static bool IsOperator(MessageEntity row) => row.Id.StartsWith("operator/", StringComparison.Ordinal);

    private static async Task<IEnumerable<MessageEntity>> ReadPendingAsync(RootAdmission admission, string tenant, string reference, CancellationToken token) =>
        (await admission.Store.RunAsync((store, ct) => (
            from birth in store.Engine.Set<RootBirthEntity>()
            join message in store.Engine.Set<StoredMessage>() on birth.Actor equals message.Target
            where birth.Tenant == tenant && birth.Reference == reference && message.InboxScope == InboxKey.FoundationOccurrenceScope &&
                message.EventMatch == null && !message.Done
            orderby message.Seq
            select message).AsNoTracking().ToListAsync(ct), token, readOnly: true)).Select(WorkflowInbox.ToKernel);
}
