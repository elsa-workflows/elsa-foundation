using System.Data;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootChildStatements
{
    internal override async Task<FoundationChildBirthProof> ConfirmBirthAsync(KernelDb db,
        Func<byte[], Task<FoundationChildBirthProof>> confirm, CancellationToken token)
    {
        // The issuance, the child's occurrence, its retirement and the parent's fence are read in one snapshot.
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var issuer = await RootAdmissionStatements.For(db).LockFormatAndReadIssuerAsync(db, token);
        return await confirm(issuer.Key);
    }
}
