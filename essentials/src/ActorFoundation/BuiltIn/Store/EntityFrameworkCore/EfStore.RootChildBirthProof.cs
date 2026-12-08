using Kernel.Foundation.Hosting;
using System.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

public sealed partial class EfStore
{
    internal static async ValueTask<FoundationChildBirthProof> ConfirmRootChildBirthAsync(Func<KernelDb> create, Contract.BoundScope scope,
        Contract.ActorRef child, string issuance, CancellationToken token)
    {
        await using var db = create();
        if (!db.UsesRootChildren || !db.UsesRootRetirement) return FoundationChildBirthProof.Unresolved;

        try
        {
            if (db.UsesSqliteRootRuntime)
                return await ReadSqliteRootSnapshotAsync(db, async _ => await ConfirmAsync(
                    await SqliteRootAdmission.ReadRootIssuerKeyAsync(db, token)), token);

            // Hold the marker and source namespace while authenticating the issuance and reading the
            // occurrence, retirement mark and disarming fence in the same physical snapshot.
            await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            // PostgreSQL rejects policy-filtered reads under this setting. Missing rows can then prove absence.
            await db.Database.ExecuteSqlRawAsync("SET LOCAL row_security = off", token);
            var (key, bindSource) = await PostgresRootAdmission.PinRootChildBirthProofAsync(db, token);
            return await ConfirmAsync(key, bindSource);
        }
        catch (Exception error) when (!token.IsCancellationRequested &&
            error is TimeoutException or SqliteException { SqliteErrorCode: 5 or 6 } or NpgsqlException { IsTransient: true })
        {
            return FoundationChildBirthProof.Unresolved;
        }

        async Task<FoundationChildBirthProof> ConfirmAsync(byte[] key, Func<FormattableString, FormattableString>? bindSource = null)
        {
            var birth = FoundationChildIssuance.Verify(key, scope.Tenant, child, issuance);
            if (birth is null) return FoundationChildBirthProof.Unresolved;
            var (partition, epoch) = birth.Fence();
            var parent = FoundationRootCreator.ReferenceFor(key, scope.Tenant, new(birth.Parent, 1));
            var creator = "root:" + birth.Child;
            var proof = await RootChildStatements.For(db).ReadBirthProofAsync(db, birth, scope.Tenant, child.Id, partition, epoch,
                parent, creator, bindSource, token);
            if (!proof.SourceReady) throw new StoreFormatException("The PostgreSQL child birth proof changed its physical source.");
            return (FoundationChildBirthProof)proof.Proof;
        }
    }
}

internal sealed partial class PostgresRootAdmission
{
    internal static async Task<(byte[] Key, Func<FormattableString, FormattableString> BindSource)> PinRootChildBirthProofAsync(
        KernelDb db, CancellationToken token)
    {
        var pin = await PostgresRootAdmissionStatements.PinRootNamespaceAsync(db, loadIssuer: true, token)
            ?? throw new StoreFormatException("Child birth proof requires the physical PostgreSQL root source.");
        var issuer = pin.Issuer ?? throw new StoreFormatException(RootIssuerMissing);
        return (issuer.Key, query => PostgresRootAdmissionStatements.WithAdmissionSource(query, pin, "/*child-birth-source*/", 6, """
            ('"FoundationRootIssuer"'), ('"FoundationRootBirths"'), ('"Instances"'), ('"Journal"'), ('"Messages"'), ('"Partitions"')
            """));
    }
}
