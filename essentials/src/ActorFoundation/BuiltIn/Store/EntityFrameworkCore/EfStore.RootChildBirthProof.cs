using Kernel.Foundation.Hosting;
using Microsoft.Data.Sqlite;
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
            return await RootChildStatements.For(db).WithBirthProofSourceAsync(db, ConfirmAsync, token);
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
