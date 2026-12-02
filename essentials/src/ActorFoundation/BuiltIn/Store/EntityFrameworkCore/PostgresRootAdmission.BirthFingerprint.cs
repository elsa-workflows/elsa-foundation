using System.Data;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    private sealed record BirthFingerprint(bool SourceReady, string? Fingerprint);

    /// <summary>Reads the creation fingerprint stored with an exact root birth, or null when the store has no birth row for it.</summary>
    /// <remarks>Only a duplicate protected start reads this, so the accepted start path keeps its round trips.</remarks>
    internal async Task<string?> ReadRootBirthFingerprintAsync(string tenant, string reference, CancellationToken token)
    {
        await using var db = create();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        var pin = db.RequiresPinnedRootNamespace ? await PinRootNamespaceAsync(db, loadIssuer: false, token) : null;
        var result = await db.Database.SqlQuery<BirthFingerprint>(WithStartSource($"""
            WITH source AS MATERIALIZED (/*start-source*/)
            SELECT source."SourceReady", (SELECT b."Fingerprint" FROM "FoundationRootBirths" b
                WHERE source."SourceReady" AND b."Tenant" = {tenant} AND b."Reference" = {reference}) AS "Fingerprint"
            FROM source
            """, pin)).SingleAsync(token);
        RequireStartSource(result.SourceReady);
        await transaction.CommitAsync(token);
        return result.Fingerprint;
    }
}
