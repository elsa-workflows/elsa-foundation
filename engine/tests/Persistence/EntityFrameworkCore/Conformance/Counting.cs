using System.Data.Common;
using Elsa.Workflows.Engine.Persistence.Conformance;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Elsa.Workflows.Engine.Persistence.EntityFrameworkCore.Conformance;

/// <summary>
/// What Entity Framework sends. PostgreSQL: a command or a COMMIT is a round trip;
/// BEGIN rides with the first command. SQLite: BEGIN, each command and COMMIT are each one call into the engine.
/// </summary>
internal sealed class Counting(bool pg) : DbCommandInterceptor, ICostCounter
{
    public sealed class TransactionCounting : DbTransactionInterceptor
    {
        public int Begun, Ended;
        public override ValueTask<DbTransaction> TransactionStartedAsync(DbConnection connection, TransactionEndEventData eventData, DbTransaction result, CancellationToken cancellationToken = default) { Interlocked.Increment(ref Begun); return new(result); }
        public override Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) { Interlocked.Increment(ref Ended); return Task.CompletedTask; }
        public override Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default) { Interlocked.Increment(ref Ended); return Task.CompletedTask; }
    }

    public readonly TransactionCounting Transactions = new();
    private int _commands;

    public void Reset() => (_commands, Transactions.Begun, Transactions.Ended) = (0, 0, 0);

    public CostReading Read() => new(_commands + Transactions.Ended + (pg ? 0 : Transactions.Begun), Transactions.Ended,
        $"commands {_commands}, begin {Transactions.Begun}, commit or rollback {Transactions.Ended}");

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default) { Interlocked.Increment(ref _commands); return new(result); }
    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default) { Interlocked.Increment(ref _commands); return new(result); }
    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default) { Interlocked.Increment(ref _commands); return new(result); }
}
