using System.Runtime.CompilerServices;
using Kernel.Foundation.Hosting;
using System.Text.RegularExpressions;
using Kernel.Durable;
using Kernel.Foundation.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{

    internal sealed record RootListRow(string? Reference, int? Status, long? EndedAt, long? TerminalRevision, string? Header, long? ParkAt, string? ParkFault, long AsOf,
        int? StoreSchema, int? MessageProtocol, int? JournalCodec, long? ParkRevision, string? ParkResolution, string? ParentReference, long? SortAt);
    internal sealed record RootPointRow(string? Reference, int? Status, long? EndedAt, long? TerminalRevision, string? Header, long? ParkAt, string? ParkFault, long AsOf,
        int? StoreSchema, int? MessageProtocol, int? JournalCodec, long? ParkRevision, string? ParkResolution, string? ParentReference);

    // Reach the listed actor's Instances row through its own birth: both seeks use a primary key. FoundationReference has no
    // index and retired rows stay in Instances, so matching on it would scan every retained run for each listed actor (#6906).
    // On PostgreSQL the birth's actor is "C"-collated; compare it under the Instances key collation too, as LoadRootsAsync does.
    internal static FormattableString WithRootParent(FormattableString query, bool postgres) => FormattableStringFactory.Create(
        query.Format.Replace("/*parent*/", RootChildParentProjection(postgres), StringComparison.Ordinal), query.GetArguments());

    private static string RootChildParentProjection(bool postgres) => $$"""
        (SELECT p."Reference" FROM "FoundationRootBirths" own
            JOIN "Instances" child ON {{(postgres ? PostgresChildInstanceKey : SqliteChildInstanceKey)}}
                AND child."FoundationReference" = own."Reference" AND child."FoundationTenant" = own."Tenant"
            JOIN "FoundationRootBirths" p ON p."Actor" = child."Parent" AND p."Tenant" = child."FoundationTenant" AND p."Creation" = 1
            WHERE own."Reference" = l."Reference" AND own."Tenant" = l."Tenant")
        """;

    private const string PostgresChildInstanceKey =
        "child.\"Id\" = own.\"Actor\" COLLATE pg_catalog.\"default\" AND child.\"Id\" COLLATE pg_catalog.\"C\" = own.\"Actor\"";

    private const string SqliteChildInstanceKey = "child.\"Id\" = own.\"Actor\"";

    // Apply the same complete-escape transform as the projector. List parameters can then be
    // cast to jsonb directly, without resolving a function through the client's search path.
    internal static string EncodeListFilter(string json) => Regex.Replace(json, """\\(?:u0000|.)""", match => match.Value switch
    {
        """\u0000""" => """\\u0000""",
        """\\""" => """\\\\""",
        _ => match.Value
    }, RegexOptions.CultureInvariant);

    internal async Task<(RootListItem Item, long AsOf)?> ReadRootActorAsync(string tenant, string reference,
        CancellationToken cancellationToken)
    {
        if (Engine is not null) throw new NotSupportedException("Qualified root actor reads require the local store.");
        await using var db = create();
        if (!postgres && db.Database.IsSqlite())
            return await RootActorStatements.For(db).ReadActorAsync(db, tenant, reference, cancellationToken);
        if (!postgres) throw new NotSupportedException("Qualified root actor reads require PostgreSQL or a shipped SQLite root store.");
        var statements = RootActorStatements.For(db);
        try
        {
            return await statements.ReadActorAsync(db, tenant, reference, cancellationToken);
        }
        catch (Exception error) when (statements.IsUnreadableSchema(error))
        {
            throw new StoreFormatException("The root actor projection has an unreadable schema.", error);
        }
        catch (Exception error) when (statements.IsRejectedSchema(error))
        {
            // PostgreSQL may reject a changed schema during query analysis, before evaluating the marker join.
            await RequireStoreVersionsAsync(db, cancellationToken);
            throw;
        }
    }

    internal async Task<RootListPage> ReadRootActorListAsync(string tenant, ActorQuery query, ActorListBookmark after, int limit,
        CancellationToken cancellationToken)
    {
        if (Engine is not null) throw new NotSupportedException("Qualified root actor lists require the local store.");
        await using var db = create();
        if (!postgres && db.Database.IsSqlite())
            return await RootActorStatements.For(db).ReadListAsync(db, tenant, query, after, limit, cancellationToken);
        if (!postgres) throw new NotSupportedException("Qualified root actor lists require PostgreSQL or a shipped SQLite root store.");
        var statements = RootActorStatements.For(db);
        try
        {
            return await statements.ReadListAsync(db, tenant, query, after, limit, cancellationToken);
        }
        catch (Exception error) when (statements.IsUnreadableSchema(error))
        {
            throw new StoreFormatException("The root list has an unreadable schema.", error);
        }
        catch (Exception error) when (statements.IsRejectedSchema(error))
        {
            await RequireStoreVersionsAsync(db, cancellationToken);
            throw;
        }
    }

    internal static RootListItem ToRootListItem(string reference, int status, long? endedAt, long? terminalRevision, string encodedHeader, long? parkAt, string? parkFault,
        long? parkRevision, string? parkResolution)
    {
        // A parked root is Faulted but has not ended: its Park commit writes no terminal mark.
        if ((InstanceStatus)status == InstanceStatus.Running || parkAt is not null
            ? endedAt is not null || terminalRevision is not null
            : endedAt is null || terminalRevision is not > 0)
            throw new StoreFormatException("The actor list terminal mark is incomplete.");
        if (parkAt is not null ? parkAt <= 0 || status != (int)InstanceStatus.Faulted || parkFault is null || parkRevision <= 0 : parkFault is not null || parkRevision is not null)
            throw new StoreFormatException("The actor list Park mark is incomplete.");
        if (parkResolution is not null && (parkResolution is not (ParkTerminating or ParkDeleting) || parkAt is null || parkRevision is not > 0))
            throw new StoreFormatException("The actor list Park resolution is invalid.");
        var header = DurableKeyJson.Read<RootHeader>(encodedHeader);
        return new(reference, header.Model, (InstanceStatus)status, endedAt, terminalRevision, header.TypeData,
            header.Labels.ToDictionary(StringComparer.Ordinal), parkAt, parkFault is null ? null : DurableKeyJson.Read<string>(parkFault))
            { ParkRevision = parkRevision, ParkResolution = parkResolution };
    }
}
