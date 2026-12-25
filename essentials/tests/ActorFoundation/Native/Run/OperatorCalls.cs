using Kernel.Durable;
using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Native.Run;

/// <summary>Admits operator commands without an ingress, in the terms the checks use.</summary>
internal static class OperatorCalls
{
    /// <summary>The admission's receipt, or null when it refused the command or its caller was late.</summary>
    internal static async Task<PostgresRootAdmission.Receipt?> AdmitRootOperatorAsync(this PostgresRootAdmission admission, string tenant,
        string reference, string operation, string kind, long? due, TimeSpan? keepFor, CancellationToken token, string? selection = null,
        bool thenDelete = false, HeldReply? reply = null, bool requireExactTarget = false, bool retryFailedDelivery = false) =>
        await admission.OperateAsync(new(tenant, reference, operation, kind, selection)
        {
            Due = due, KeepFor = keepFor, ThenDelete = thenDelete, Reply = reply, ExactTarget = requireExactTarget,
            RetryFailedDelivery = retryFailedDelivery
        }, token) is { Actor: { } actor, Outcome: not Contract.AdmissionOutcome.Refused } admitted
            ? new(actor.Id, admitted.Outcome == Contract.AdmissionOutcome.Duplicate)
            : null;

    internal static async Task<Contract.Admission> OperateAsync(this SqliteRootAdmission admission, string tenant, Contract.ActorRef reference,
        string operation, string kind, string selection, long? due, TimeSpan? keepFor, CancellationToken token, bool thenDelete = false,
        bool retryFailedDelivery = false) =>
        (await admission.OperateAsync(new(tenant, reference.Id, operation, kind, selection)
        {
            Due = due, KeepFor = keepFor, ThenDelete = thenDelete, RetryFailedDelivery = retryFailedDelivery
        }, token))!;

    /// <summary>The inbox row's id and header of a command that a check writes itself.</summary>
    internal static (string Id, string Header) Encode(string reference, string operation, string kind, FoundationParkMark? park = null,
        long? window = null, bool thenDelete = false, string? replyAddress = null) =>
        OperatorEnvelope.Encode(new("", reference, operation, kind, null)
        {
            ThenDelete = thenDelete, Reply = replyAddress is null ? null : new(replyAddress, 0)
        }, operation, OperatorEnvelope.Digest(operation), creation: 1, terminal: null, park, window, failedDelivery: null);
}
