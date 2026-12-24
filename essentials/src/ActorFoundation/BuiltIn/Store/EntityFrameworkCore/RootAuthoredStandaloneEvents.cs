using Kernel.Durable;
using Kernel.Foundation.Hosting;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal static class RootAuthoredStandaloneEvents
{
    internal const string Host = "FoundationAuthoredStandaloneEventHost";
    internal const string Transfers = "FoundationAuthoredStandaloneEventTransfers";
    internal const string PageIndex = "IX_FoundationAuthoredStandaloneEventTransfers_Page";
    internal const string PageColumns = """("CommittedAt", "Occurrence")""";
    private const int PageSize = 32;

    internal static string HostColumns(bool sqlite, bool optionalPublisher)
    {
        var singleton = sqlite ? "INTEGER" : "boolean";
        var text = sqlite ? "TEXT COLLATE BINARY" : """text COLLATE "C" """;
        var required = optionalPublisher ? "" : " NOT NULL";
        return $"""
            "Singleton" {singleton} PRIMARY KEY CHECK ("Singleton" = true) REFERENCES "FoundationRootIssuer" ("Singleton"),
            "Tenant" {text}{required} CHECK (length("Tenant") BETWEEN 1 AND 64)
            """;
    }

    internal static string TransferColumns(bool sqlite)
    {
        var text = sqlite ? "TEXT COLLATE BINARY" : """text COLLATE "C" """;
        var flag = sqlite ? "INTEGER" : "boolean";
        var clock = sqlite ? "INTEGER" : "bigint";
        return FormattableString.Invariant($"""
            "Occurrence" {text} PRIMARY KEY NOT NULL CHECK (length("Occurrence") = 64),
            "Publisher" {text} NOT NULL REFERENCES "FoundationRootBirths" ("Reference"),
            "Partition" integer NOT NULL CHECK ("Partition" >= 0),
            "EventName" {text} NOT NULL CHECK (octet_length("EventName") BETWEEN 1 AND {FoundationMetadataLimits.NameBytes}),
            "Payload" {text} CHECK (octet_length("Payload") <= {FoundationMetadataLimits.EventContentBytes}),
            "PayloadEscaped" {flag} NOT NULL CHECK ("PayloadEscaped" IN (false, true) AND (NOT "PayloadEscaped" OR "Payload" IS NOT NULL)),
            "CommittedAt" {clock} NOT NULL CHECK ("CommittedAt" > 0),
            "Fingerprint" {text} NOT NULL CHECK (length("Fingerprint") = 64)
            """);
    }

    internal static async Task InstallAsync(KernelDb db, bool create, CancellationToken token)
    {
        var expected = db.PublicEventHost?.AuthoredStandaloneTenant;
        if (create)
        {
            if (expected is null && !db.AllowsDisabledAuthoredStandaloneEvents)
                throw new StoreFormatException("Select an ordinary publisher scope for the authored standalone Event profile.");
            await StandaloneEventStatements.For(db).InsertHostAsync(db, expected, token);
        }
        await ReadTenantAsync(db, bind: null, token);
    }

    internal static async Task<string?> ReadTenantAsync(KernelDb db, Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        if (!db.UsesAuthoredStandaloneEvents || db.Database.CurrentTransaction is null)
            throw new NotSupportedException("Authored standalone Events require the selected provider transaction.");
        var selected = await StandaloneEventStatements.For(db).ReadHostAsync(db, db.AllowsDisabledAuthoredStandaloneEvents, bind, token);
        var expected = db.PublicEventHost?.AuthoredStandaloneTenant;
        // A present singleton with SQL NULL explicitly disables the relay. Missing authority is invalid in either mode.
        if (!selected.SourceReady || selected.Installed is not true ||
            (selected.Tenant is { } tenant ? !IsOrdinaryTenant(tenant) : !db.AllowsDisabledAuthoredStandaloneEvents) ||
            (db.AllowsDisabledAuthoredStandaloneEvents || expected is not null) && selected.Tenant != expected)
            throw new StoreFormatException("The selected authored standalone Event publisher scope does not belong to the installed store.");
        return selected.Tenant;
    }

    private static bool IsOrdinaryTenant(string tenant) => tenant.Length is >= 1 and <= 64 &&
        tenant.All(value => value is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');

    internal static async Task CaptureAsync(KernelDb db, EfStore.WorkerRoot root, RootPublicEventTicket ticket, string tenant,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        if (root.Tenant != tenant) return;
        var name = ticket.QualifiedKey[(tenant.Length + 1)..];
        var committed = ticket.Author!.AcceptedAt!.Value;
        var (payload, escaped) = ticket.Payload;
        var fingerprint = Fingerprint(tenant, ticket.Occurrence, root.Reference, root.Partition, name, payload, escaped, committed);
        var count = await StandaloneEventStatements.For(db).InsertTransferAsync(db, root, ticket.Occurrence, tenant, name, payload, escaped,
            committed, fingerprint, bind, token);
        if (count != 1) throw new StoreFormatException("The authored Event transfer could not bind its exact committed publisher.");
    }

    internal static async Task<IReadOnlyList<AuthoredStandaloneEvent>> ReadAsync(KernelDb db, Contract.BoundScope scope,
        AuthoredStandaloneEventCursor? after, Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        await RequireScopeAsync(db, scope, bind, token);
        if (after is not null && (after.CommittedAt <= 0 || !FoundationRootCreator.IsGeneratedReference(after.Occurrence)))
            throw new ArgumentException("The standalone Event cursor is invalid.", nameof(after));
        var rows = await StandaloneEventStatements.For(db).ReadTransfersAsync(db, after?.CommittedAt ?? 0, after?.Occurrence ?? "", PageSize,
            bind, token);
        return rows.Select(row =>
        {
            if (row.Fingerprint != Fingerprint(scope.Tenant, row.Occurrence, row.Publisher, row.Partition, row.EventName,
                    row.Payload, row.PayloadEscaped, row.CommittedAt))
                throw new InvalidDataException("The pending standalone Event does not match its captured publication.");
            return new AuthoredStandaloneEvent(row.Occurrence, new(row.Publisher), row.EventName,
                RootAdmissionWire.DecodePayload(row.Payload, row.PayloadEscaped), row.CommittedAt, row.Fingerprint);
        }).ToArray();
    }

    internal static async Task<bool> AcknowledgeAsync(KernelDb db, Contract.BoundScope scope, string occurrence, string fingerprint,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        await RequireScopeAsync(db, scope, bind, token);
        if (!FoundationRootCreator.IsGeneratedReference(occurrence) || !FoundationRootCreator.IsGeneratedReference(fingerprint))
            throw new ArgumentException("The standalone Event acknowledgement is invalid.");
        return await StandaloneEventStatements.For(db).DeleteTransferAsync(db, occurrence, fingerprint, scope.Tenant, bind, token) == 1;
    }

    private static async Task RequireScopeAsync(KernelDb db, Contract.BoundScope scope,
        Func<FormattableString, FormattableString>? bind, CancellationToken token)
    {
        if (scope.IsHostIsolated || await ReadTenantAsync(db, bind, token) != scope.Tenant)
            throw new NotSupportedException("This actor scope cannot transfer authored standalone Events.");
    }

    private static string Fingerprint(string tenant, string occurrence, string publisher, int partition, string name,
        string? payload, bool escaped, long committedAt) => FoundationRootCreator.OperationDigest(DurableKeyJson.Write(
            new { Kind = "standalone-event-transfer/1", tenant, occurrence, publisher, partition, name, payload, escaped, committedAt }));
}
