using Kernel.Foundation.Hosting;
using Contract = Kernel.Foundation.Contracts;
using static Kernel.Foundation.Hosting.RootAdmissionWire;

namespace Kernel.EntityFramework;

internal sealed partial class SqliteRootAdmission
{
    internal async Task<Contract.Admission> AdmitKeyedAsync(string tenant, Contract.Target.Key target, string id, string kind,
        string? payload, long? due, TimeSpan? keepFor, string actorType, CancellationToken token) =>
        (await AdmitKeyedCoreAsync(tenant, target, id, kind, payload, due, keepFor, actorType, null, token))!;

    internal Task<Contract.Admission?> AdmitKeyedRequestAsync(HeldRootRequest caller, Contract.Target.Key target, string kind,
        string? payload, string actorType, CancellationToken token, RootAdmissionPressure.Attempt? reserved) =>
        AdmitKeyedCoreAsync(caller.Tenant, target, caller.Caller.Id, kind, payload, null, caller.KeepFor, actorType, caller, token, reserved);

    private async Task<Contract.Admission?> AdmitKeyedCoreAsync(string tenant, Contract.Target.Key target, string id, string kind,
        string? payload, long? due, TimeSpan? keepFor, string actorType, HeldRootRequest? caller, CancellationToken token,
        RootAdmissionPressure.Attempt? reserved = null)
    {
        var window = ReceiptWindow(deduplicationWindow, keepFor);
        if (RootKeyedAdmission.Prepare(tenant, target, id, kind, payload, due, (long)window.TotalMilliseconds, actorType) is not { } request)
            return new(Contract.AdmissionOutcome.Refused);

        using var localAttempt = reserved is null ? pressure?.Begin(tenant, request.Start is null ? RootAdmissionKind.Input : RootAdmissionKind.Start) : null;
        var attempt = reserved ?? localAttempt;
        return await WriteAsync(async (db, ct) =>
        {
            if (request.Start is not null &&
                await RootPublicEventHost.ReadAsync(db, ct) is { ProtectsStarts: true })
                throw new NotSupportedException("Starting a caller-key root requires a host without root start protection.");
            var issuer = await ReadIssuerAsync(db, ct);
            return await RootKeyedAdmission.ApplyAsync(db, request, issuer.Key, issuer.PartitionCount, caller,
                async (life, readToken) =>
                {
                    var receiver = new MessageTransaction(db, await ReadClockAsync(db, readToken));
                    var address = await receiver.FindRootAsync(tenant, life.Reference, exclusive: false, readToken);
                    return address is not null && address.Id == life.Address.Id &&
                        (await MessageAdmission.FindReceiverAsync(receiver, address, tenant, life.Reference, caller is not null, readToken)).Receives;
                }, attempt, ct);
        }, token, attempt);
    }
}
