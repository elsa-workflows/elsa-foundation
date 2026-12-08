using System.Data;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootChildStatements
{
    internal override async Task<FoundationChildBirthProof> WithBirthProofSourceAsync(KernelDb db,
        Func<byte[], Func<FormattableString, FormattableString>?, Task<FoundationChildBirthProof>> confirm, CancellationToken token)
    {
        // Hold the marker and source namespace while authenticating the issuance and reading the
        // occurrence, retirement mark and disarming fence in the same physical snapshot.
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        // PostgreSQL rejects policy-filtered reads under this setting. Missing rows can then prove absence.
        await db.Database.ExecuteSqlRawAsync("SET LOCAL row_security = off", token);
        var (key, bindSource) = await PinBirthProofAsync(db, token);
        return await confirm(key, bindSource);
    }

    private static async Task<(byte[] Key, Func<FormattableString, FormattableString> BindSource)> PinBirthProofAsync(
        KernelDb db, CancellationToken token)
    {
        var pin = await PostgresRootAdmissionStatements.PinRootNamespaceAsync(db, loadIssuer: true, token)
            ?? throw new StoreFormatException("Child birth proof requires the physical PostgreSQL root source.");
        var issuer = pin.Issuer ?? throw new StoreFormatException(PostgresRootAdmission.RootIssuerMissing);
        return (issuer.Key, query => PostgresRootAdmissionStatements.WithAdmissionSource(query, pin, "/*child-birth-source*/", 6, """
            ('"FoundationRootIssuer"'), ('"FoundationRootBirths"'), ('"Instances"'), ('"Journal"'), ('"Messages"'), ('"Partitions"')
            """));
    }
}
