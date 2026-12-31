namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

/// <summary>
/// A take shortens the lock timeout of its session on SQL Server and MySQL (EfActorOwnershipStore.TakeInTransactionAsync). The application may use the same
/// pooled session next, so the timeout must be back at its default after the take.
/// </summary>
internal static class LockTimeoutChecks
{
    /// <param name="workers">Opens the store's contexts on a pool of one session.</param>
    internal static async Task RunAsync(string engine, Func<EngineDb> workers)
    {
        var sql = engine == "sqlserver"
            ? "SELECT CONCAT(@@SPID, '/', @@LOCK_TIMEOUT)"
            : "SELECT CONCAT(CONNECTION_ID(), '/', @@SESSION.innodb_lock_wait_timeout)";
        var before = await ReadAsync();
        var taken = await StoreFixture.Create(workers).TakeAsync([0, 1], "p", TimeSpan.FromSeconds(9));
        var after = await ReadAsync();
        Console.WriteLine($"session and lock timeout before the take {before}, after it {after}");
        Check.That(taken.Taken.Count == 2 && before == after, "the session is back at its own lock timeout after a take");

        async Task<string?> ReadAsync()
        {
            await using var db = workers();
            return await DatabaseSessions.ReadAsync(db, sql);
        }
    }
}
