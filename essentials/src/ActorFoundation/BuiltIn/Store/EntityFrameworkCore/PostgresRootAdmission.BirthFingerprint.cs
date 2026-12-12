using System.Data;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    /// <summary>Reads the creation fingerprint stored with an exact root birth, or null when the store has no birth row for it.</summary>
    /// <remarks>Only a duplicate protected start reads this, so the accepted start path keeps its round trips.</remarks>
    internal async Task<string?> ReadRootBirthFingerprintAsync(string tenant, string reference, CancellationToken token)
    {
        await using var db = create();
        var statements = RootAdmissionStatements.For(db);
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        var pin = db.RequiresPinnedRootNamespace ? await statements.PinAsync(db, loadIssuer: false, token) : null;
        var fingerprint = await statements.ReadBirthFingerprintAsync(db, pin, tenant, reference, token);
        await transaction.CommitAsync(token);
        return fingerprint;
    }
}
