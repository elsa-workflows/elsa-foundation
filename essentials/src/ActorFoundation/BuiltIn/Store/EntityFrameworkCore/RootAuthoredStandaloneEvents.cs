using Kernel.Durable;
using Kernel.Foundation.Hosting;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal static class RootAuthoredStandaloneEvents
{
    private const int PageSize = 32;

    internal static async Task InstallAsync(KernelDb db, bool create, CancellationToken token)
    {
        var expected = db.PublicEventHost?.AuthoredStandaloneTenant;
        if (create)
            await StandaloneEventStatements.For(db).InsertHostAsync(db, expected, token);
        await ReadTenantAsync(db, token);
    }

    internal static async Task<string?> ReadTenantAsync(KernelDb db, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null)
            throw new NotSupportedException("Authored standalone Events require the selected provider transaction.");
        var selected = await StandaloneEventStatements.For(db).ReadHostAsync(db, token);
        var expected = db.PublicEventHost?.AuthoredStandaloneTenant;
        // A present singleton with SQL NULL explicitly disables the relay. Missing authority is invalid.
        if (selected is null ||
            selected.Tenant is { } tenant && !IsOrdinaryTenant(tenant) || selected.Tenant != expected)
            throw new StoreFormatException("The selected authored standalone Event publisher scope does not belong to the installed store.");
        return selected.Tenant;
    }

    private static bool IsOrdinaryTenant(string tenant) => tenant.Length is >= 1 and <= 64 &&
        tenant.All(value => value is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');

    internal static async Task CaptureAsync(KernelDb db, EfStore.WorkerRoot root, RootPublicEventTicket ticket, string tenant, CancellationToken token)
    {
        if (root.Tenant != tenant) return;
        var name = ticket.QualifiedKey[(tenant.Length + 1)..];
        var committed = ticket.Author!.AcceptedAt!.Value;
        var (payload, escaped) = ticket.Payload;
        var fingerprint = Fingerprint(tenant, ticket.Occurrence, root.Reference, root.Partition, name, payload, escaped, committed);
        var count = await StandaloneEventStatements.For(db).InsertTransferAsync(db, root, ticket.Occurrence, tenant, name, payload, escaped,
            committed, fingerprint, token);
        if (count != 1) throw new StoreFormatException("The authored Event transfer could not bind its exact committed publisher.");
    }

    internal static async Task<IReadOnlyList<AuthoredStandaloneEvent>> ReadAsync(KernelDb db, Contract.BoundScope scope,
        AuthoredStandaloneEventCursor? after, CancellationToken token)
    {
        await RequireScopeAsync(db, scope, token);
        if (after is not null && (after.CommittedAt <= 0 || !FoundationRootCreator.IsGeneratedReference(after.Occurrence)))
            throw new ArgumentException("The standalone Event cursor is invalid.", nameof(after));
        var rows = await StandaloneEventStatements.For(db).ReadTransfersAsync(db, after?.CommittedAt ?? 0, after?.Occurrence ?? "", PageSize, token);
        return rows.Select(row =>
        {
            if (row.Fingerprint != Fingerprint(scope.Tenant, row.Occurrence, row.Publisher, row.Partition, row.EventName,
                    row.Payload, row.PayloadEscaped, row.CommittedAt))
                throw new InvalidDataException("The pending standalone Event does not match its captured publication.");
            return new AuthoredStandaloneEvent(row.Occurrence, new(row.Publisher), row.EventName,
                RootAdmissionWire.DecodePayload(row.Payload, row.PayloadEscaped), row.CommittedAt, row.Fingerprint);
        }).ToArray();
    }

    internal static async Task<bool> AcknowledgeAsync(KernelDb db, Contract.BoundScope scope, string occurrence, string fingerprint, CancellationToken token)
    {
        await RequireScopeAsync(db, scope, token);
        if (!FoundationRootCreator.IsGeneratedReference(occurrence) || !FoundationRootCreator.IsGeneratedReference(fingerprint))
            throw new ArgumentException("The standalone Event acknowledgement is invalid.");
        return await StandaloneEventStatements.For(db).DeleteTransferAsync(db, occurrence, fingerprint, scope.Tenant, token) == 1;
    }

    private static async Task RequireScopeAsync(KernelDb db, Contract.BoundScope scope, CancellationToken token)
    {
        if (scope.IsHostIsolated || await ReadTenantAsync(db, token) != scope.Tenant)
            throw new NotSupportedException("This actor scope cannot transfer authored standalone Events.");
    }

    private static string Fingerprint(string tenant, string occurrence, string publisher, int partition, string name,
        string? payload, bool escaped, long committedAt) => FoundationRootCreator.OperationDigest(DurableKeyJson.Write(
            new { Kind = "standalone-event-transfer/1", tenant, occurrence, publisher, partition, name, payload, escaped, committedAt }));
}
