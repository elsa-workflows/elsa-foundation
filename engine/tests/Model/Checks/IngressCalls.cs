using Elsa.Workflows.Engine.Actors;
using Elsa.Workflows.Engine.Partitions;
using ActorCore = Elsa.Actors.Core;
using Contract = Elsa.Workflows.Engine.Contracts;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;

/// <summary>What a start answered: its workflow, and whether an earlier start created it.</summary>
internal sealed record Receipt(string Reference, bool Duplicate);

/// <summary>What a message for one workflow answered.</summary>
internal enum DirectResult { Accepted, Duplicate, Refused, MissingTarget, Expired }

/// <summary>Starts and messages as the checks send them.</summary>
internal static class IngressCalls
{
    internal static async Task<Receipt> AdmitAsync(this RootAdmission admission, string tenant, string operation, StartSpec spec,
        long? due = null, TimeSpan? keepFor = null, CancellationToken cancellationToken = default) =>
        Read(await admission.StartAsync(new(tenant, operation, spec) { Due = due, KeepFor = keepFor }, cancellationToken))!;

    private static Receipt? Read(Contract.Admission? admission) => admission is null ? null
        : new(admission.Actor!.Value.Id, admission.Outcome == Contract.AdmissionOutcome.Duplicate);

    /// <returns>True for a new message, false for a duplicate and null for a refusal.</returns>
    internal static async Task<bool?> AdmitDirectAsync(this RootAdmission admission, string tenant, string reference, string id,
        string kind, string? payload = null, long? due = null, TimeSpan? keepFor = null, CancellationToken cancellationToken = default) =>
        await admission.AdmitDirectResultAsync(tenant, reference, id, kind, payload, due, keepFor, cancellationToken) switch
        {
            DirectResult.Accepted => true,
            DirectResult.Duplicate => false,
            _ => null
        };

    internal static async Task<DirectResult> AdmitDirectResultAsync(this RootAdmission admission, string tenant, string reference,
        string id, string kind, string? payload = null, long? due = null, TimeSpan? keepFor = null, CancellationToken cancellationToken = default) =>
        ReadDirect(await admission.SendAsync(new(tenant, reference, id, kind, payload) { Due = due, KeepFor = keepFor }, cancellationToken));

    internal static async Task<DirectResult> AdmitDirectRequestAsync(this RootAdmission admission, string tenant, string reference,
        string kind, string? payload, string node, Request request, bool early, CancellationToken cancellationToken, TimeSpan? keepFor = null,
        long? dueAt = null) =>
        DirectMessage.FromRequest(new(tenant, node, request, early, keepFor), reference, kind, payload) is { } message
            ? ReadDirect(await admission.SendAsync(message with { Due = dueAt }, cancellationToken))
            : DirectResult.Refused;

    private static DirectResult ReadDirect(Contract.Admission? admission) => admission switch
    {
        null => DirectResult.Expired,
        { Outcome: Contract.AdmissionOutcome.Accepted } => DirectResult.Accepted,
        { Outcome: Contract.AdmissionOutcome.Duplicate } => DirectResult.Duplicate,
        { Reason: Contract.RefusalReason.TargetMismatch } => DirectResult.MissingTarget,
        _ => DirectResult.Refused
    };

    internal static async Task<Contract.Admission> StartAsync(this RootAdmission admission, string tenant, string operation, StartSpec spec,
        long? due, TimeSpan? keepFor, CancellationToken token) =>
        (await admission.StartAsync(new(tenant, operation, spec) { Due = due, KeepFor = keepFor }, token))!;

    internal static async Task<Contract.Admission> SendAsync(this RootAdmission admission, string tenant, ActorCore.ActorRef reference,
        string id, string kind, string? payload, long? due, TimeSpan? keepFor, CancellationToken token) =>
        (await admission.SendAsync(new(tenant, reference.Id, id, kind, payload) { Due = due, KeepFor = keepFor }, token))!;

    internal static async Task<HeldRootAdmission> SendRequestAsync(this RootAdmission admission, HeldRootRequest request, string reference,
        string kind, string? payload, CancellationToken token) =>
        DirectMessage.FromRequest(request, reference, kind, payload) is { } message
            ? (await admission.SendAsync(message, token)).ForCaller() : HeldRootAdmission.Refused;
}
