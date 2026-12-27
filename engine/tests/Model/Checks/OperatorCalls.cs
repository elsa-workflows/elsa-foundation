using Elsa.Workflows.Engine.Durable;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Actors;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>Admits operator commands without an ingress, in the terms the checks use.</summary>
internal static class OperatorCalls
{
    /// <summary>The admission's receipt, or null when it refused the command or its caller was late.</summary>
    internal static async Task<Receipt?> AdmitRootOperatorAsync(this RootAdmission admission, string tenant,
        string reference, string operation, string kind, long? due, TimeSpan? keepFor, CancellationToken token, string? selection = null,
        bool thenDelete = false, HeldReply? reply = null, bool requireExactTarget = false, bool retryFailedDelivery = false) =>
        await admission.OperateAsync(new(tenant, reference, operation, kind, selection)
        {
            Due = due, KeepFor = keepFor, ThenDelete = thenDelete, Reply = reply, ExactTarget = requireExactTarget,
            RetryFailedDelivery = retryFailedDelivery
        }, token) is { Actor: { } actor, Outcome: not Contract.AdmissionOutcome.Refused } admitted
            ? new(actor.Id, admitted.Outcome == Contract.AdmissionOutcome.Duplicate)
            : null;

    internal static async Task<Contract.Admission> OperateAsync(this RootAdmission admission, string tenant, ActorCore.ActorRef reference,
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
        }, OperatorEnvelope.Digest(operation), creation: 1, terminal: null, park, window, failedDelivery: null);
}
