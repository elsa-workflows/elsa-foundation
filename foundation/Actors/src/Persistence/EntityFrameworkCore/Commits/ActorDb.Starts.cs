using Microsoft.EntityFrameworkCore;

namespace Elsa.Actors.Persistence.EntityFrameworkCore.Commits;

public abstract partial class ActorDb
{
    protected internal virtual Task<long?> ReadDeadlineAsync(DbContext context, PreparedRootStart start, CancellationToken token) =>
        throw new NotSupportedException();

    protected internal virtual Task RecordPreparationAsync(DbContext context, PreparedRootStart start, string? executable, CancellationToken token) =>
        throw new NotSupportedException();

    protected internal virtual Task<bool> RemovePreparationAsync(DbContext context, PreparedRootStart start, CancellationToken token) =>
        throw new NotSupportedException();

    protected internal virtual Task<bool> RetainResponseAsync(DbContext context, string reference, string key, long capturedAt, bool present,
        byte[]? payload, CancellationToken token) => throw new NotSupportedException();
}
