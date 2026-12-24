using System.Data;
using Kernel.EntityFramework;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.Foundation.Postgres;

public static partial class PostgresPreviewHosting
{
    /// <summary>Binds the private source-owned handoff to the same store and tenant as protected admission.</summary>
    public static IPreparedRootStartHandoff BindPreparedRootStartQualification(Func<KernelDb> open, PostgresDirectRequests requests,
        Contract.BoundScope scope)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(requests);
        requests.RequireSharedStore(open);
        _ = requests.BindProtectedRootStarts(scope);
        return new BoundPreparedRootStartHandoff(protect => requests.BindProtectedRootStarts(scope, protect),
            (actor, issuance, token) => HasAcceptedPreparedStartAsync(open, scope, actor, issuance, token),
            (actor, issuance, token) => ConfirmPreparedStartAsync(open, scope, actor, issuance, token),
            (actor, issuance, key, token) => ReadRetainedRootResponseAsync(open, scope, actor, issuance, key, token),
            (operation, sourceDigest, deliveries, allowNew, token) => requests.DeliverPreparedWaitsAsync(scope, operation, sourceDigest, deliveries, allowNew, token),
            (executable, token) => HasLiveExecutableAsync(open, scope, executable, token));
    }

    private static async Task<PreparedRootResponse?> ReadRetainedRootResponseAsync(Func<KernelDb> open, Contract.BoundScope scope,
        Contract.ActorRef actor, string issuance, string responseKey, CancellationToken token)
    {
        await using var db = open();
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
        var issuer = await RootAdmissionStatements.For(db).LockFormatAndReadIssuerAsync(db, token);
        var birth = RootPreparedStarts.Verify(issuer.Key, scope, actor, issuance);
        return birth is null ? null : await EfStore.ReadRetainedRootResponseAsync(db, birth, responseKey, token);
    }

    /// <summary>Confirms the exact protected held start against the stored births.</summary>
    public static async Task<RootStartProof> ConfirmPreparedStartAsync(Func<KernelDb> open, Contract.BoundScope scope,
        Contract.ActorRef actor, string issuance, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(scope);
        try
        {
            await using var db = open();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
            var issuer = await RootAdmissionStatements.For(db).LockFormatAndReadIssuerAsync(db, cancellationToken);
            if (RootPreparedStarts.Verify(issuer.Key, scope, actor, issuance) is not { } stage)
                return RootStartProof.Unresolved;
            var now = await RootAdmissionStatements.For(db).ReadClockAsync(db, cancellationToken);
            await RootPreparedStarts.ExpireAsync(db, stage, now, cancellationToken);
            var proof = await PreparedStartStatements.For(db).ReadProofAsync(db, stage, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return proof;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
            error is TimeoutException or NpgsqlException { IsTransient: true })
        {
            return RootStartProof.Unresolved;
        }
    }

    // Separately proves admission without changing the lifetime proof used for releasing executable pins.
    internal static async Task<bool> HasAcceptedPreparedStartAsync(Func<KernelDb> open, Contract.BoundScope scope,
        Contract.ActorRef actor, string issuance, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(scope);
        try
        {
            await using var db = open();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
            var issuer = await RootAdmissionStatements.For(db).LockFormatAndReadIssuerAsync(db, cancellationToken);
            var stage = RootPreparedStarts.Verify(issuer.Key, scope, actor, issuance);
            if (stage is null) return false;
            var accepted = await PreparedStartStatements.For(db).HasAcceptedBirthAsync(db, stage, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return accepted;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
            error is TimeoutException or NpgsqlException { IsTransient: true })
        {
            return false;
        }
    }

    /// <summary>Whether a non-retired root of the scope, or a birth not yet turned, carries the executable label; null when a
    /// transient failure left it unknown.</summary>
    internal static async Task<bool?> HasLiveExecutableAsync(Func<KernelDb> open, Contract.BoundScope scope, string executable,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(scope);
        try
        {
            await using var db = open();
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken);
            await RootAdmissionStatements.For(db).LockFormatAsync(db, cancellationToken);
            var present = await PreparedStartStatements.For(db).HasLiveExecutableAsync(db, scope.Tenant, executable, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return present;
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
            error is TimeoutException or NpgsqlException { IsTransient: true })
        {
            return null;
        }
    }

    /// <summary>Removes one bounded page of expired held-root preparations for this scope.</summary>
    public static async Task<int> PrunePreparedStartsAsync(Func<KernelDb> open, Contract.BoundScope scope,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(open);
        ArgumentNullException.ThrowIfNull(scope);
        await using var db = open();
        await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
        await RootAdmissionStatements.For(db).LockFormatAsync(db, cancellationToken);
        var now = await RootAdmissionStatements.For(db).ReadClockAsync(db, cancellationToken);
        var count = await PreparedStartStatements.For(db).PruneAsync(db, scope.Tenant, now, cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return count;
    }
}
