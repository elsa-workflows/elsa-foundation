using System.Data;
using Kernel.Foundation.Hosting;
using Microsoft.EntityFrameworkCore;
using Contract = Kernel.Foundation.Contracts;

namespace Kernel.EntityFramework;

internal sealed partial class PostgresRootAdmission
{
    internal IAuthoredStandaloneEventOutbox BindAuthoredStandaloneEvents(Contract.BoundScope scope) =>
        new BoundAuthoredStandaloneEventOutbox(
            (after, token) => WithAuthoredStandaloneEventSourceAsync(db =>
                RootAuthoredStandaloneEvents.ReadAsync(db, scope, after, token), token),
            (occurrence, fingerprint, token) => WithAuthoredStandaloneEventSourceAsync(db =>
                RootAuthoredStandaloneEvents.AcknowledgeAsync(db, scope, occurrence, fingerprint, token), token));

    private async Task<T> WithAuthoredStandaloneEventSourceAsync<T>(
        Func<KernelDb, Task<T>> work, CancellationToken token)
    {
        await using var db = create();
        db.Database.SetCommandTimeout(TimeSpan.FromSeconds(2));
        await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        await RootAdmissionStatements.For(db).LockFormatAsync(db, token);
        var result = await work(db);
        await transaction.CommitAsync(token);
        return result;
    }
}

internal sealed class BoundAuthoredStandaloneEventOutbox(
    Func<AuthoredStandaloneEventCursor?, CancellationToken, Task<IReadOnlyList<AuthoredStandaloneEvent>>> read,
    Func<string, string, CancellationToken, Task<bool>> acknowledge) : IAuthoredStandaloneEventOutbox
{
    public ValueTask<IReadOnlyList<AuthoredStandaloneEvent>> ReadAsync(AuthoredStandaloneEventCursor? after = null,
        CancellationToken cancellationToken = default) => new(read(after, cancellationToken));

    public ValueTask<bool> AcknowledgeAsync(string occurrence, string transferFingerprint, CancellationToken cancellationToken = default) =>
        new(acknowledge(occurrence, transferFingerprint, cancellationToken));
}
