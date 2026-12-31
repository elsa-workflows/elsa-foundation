namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>Reads what callers sent to a workflow, before its owner takes it.</summary>
internal static class AdmissionReads
{
    internal static Task<CreationAddress?> ResolveAsync(this RootAdmission admission, string tenant, string reference, CancellationToken token) =>
        admission.Store.RunAsync((store, ct) => PendingMessages.ResolveAsync(store.Engine, tenant, reference, ct), token, readOnly: true);

    internal static Task<Message?> ReadPendingCreatorAsync(this RootAdmission admission, string tenant, string reference, CancellationToken token) =>
        admission.Store.RunAsync((store, ct) => PendingMessages.CreatorAsync(store.Engine, tenant, reference, ct), token, readOnly: true);

    /// <summary>The messages and the schedule controls that wait for a workflow, in order of arrival.</summary>
    internal static Task<IReadOnlyList<Message>> ReadPendingDirectAsync(this RootAdmission admission, string tenant, string reference,
        CancellationToken token) =>
        admission.Store.RunAsync((store, ct) => PendingMessages.DirectAsync(store.Db, store.Engine, tenant, reference, ct), token, readOnly: true);

    /// <summary>The first operator command that waits for a workflow and may run now, or null.</summary>
    internal static async Task<Message?> ReadDueRootOperatorAsync(this RootAdmission admission, string tenant, string reference, CancellationToken token)
    {
        var now = await admission.ReadTimeAsync(token);
        return await admission.Store.RunAsync((store, ct) =>
            PendingMessages.DueOperatorAsync(store.Engine, tenant, reference, now, ct), token, readOnly: true);
    }
}
