using System.Data;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.Foundation.Hosting.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    internal async Task<Contract.Admission> AdmitKeyedAsync(string tenant, Contract.Target.Key target, string id, string kind,
        string? payload, long? due, TimeSpan? keepFor, string actorType, CancellationToken token) =>
        (await AdmitKeyedCoreAsync(tenant, target, id, kind, payload, due, keepFor, actorType, null, token))!;

    internal Task<Contract.Admission?> AdmitKeyedRequestAsync(HeldRootRequest caller, Contract.Target.Key target, string kind,
        string? payload, string? actorType, CancellationToken token)
    {
        if (!IsValidReplyNode(caller.Node))
            return Task.FromResult<Contract.Admission?>(new(Contract.AdmissionOutcome.Refused));
        return AdmitKeyedCoreAsync(caller.Tenant, target, caller.Caller.Id, kind, payload, null, caller.KeepFor, actorType, caller, token);
    }

    private async Task<Contract.Admission?> AdmitKeyedCoreAsync(string tenant, Contract.Target.Key target, string id, string kind,
        string? payload, long? due, TimeSpan? keepFor, string? actorType, HeldRootRequest? caller, CancellationToken token)
    {
        await using var db = create();
        var window = ReceiptWindow(deduplicationWindow, keepFor);
        if (RootKeyedAdmission.Prepare(tenant, target, id, kind, payload, due, (long)window.TotalMilliseconds, actorType) is not { } request)
            return new(Contract.AdmissionOutcome.Refused);

        using var attempt = pressure?.Begin(tenant, request.Start is null ? RootAdmissionKind.Input : RootAdmissionKind.Start);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        var issuer = await RootAdmissionStatements.For(db).LockFormatAndReadIssuerAsync(db, token);
        if (request.Start is not null)
        {
            if (await RootPublicEventHost.ReadAsync(db, token) is { ProtectsStarts: true })
                throw new NotSupportedException("Starting a caller-key root requires a host without root start protection.");
        }
        await RootAdmissionStatements.For(db).LockCallerKeyAsync(db, tenant + "/" + FoundationRootCreator.OperationDigest(target.CallerKey), token);
        var result = await RootKeyedAdmission.ApplyAsync(db, request, issuer.Key, issuer.PartitionCount, caller, CanReceiveAsync, attempt, token);
        await CommitAsync(db, transaction, token);
        if (result?.Outcome == Contract.AdmissionOutcome.Accepted) attempt?.Committed();
        return result;

        async Task<bool> CanReceiveAsync(RootKeyedAdmission.Life life, CancellationToken ct)
        {
            var address = await RootAddressAsync(db, tenant, life.Reference, ct);
            if (address is not { Creation: 1 } || address.Id != life.Address.Id) return false;
            var status = await AdmissionStatusAsync(db, address, tenant, life.Reference, ct, requireCheckpoint: caller is not null);
            return await AcceptsDirectInputAsync(db, address, tenant, life.Reference, status, caller is not null, ct);
        }
    }
}
