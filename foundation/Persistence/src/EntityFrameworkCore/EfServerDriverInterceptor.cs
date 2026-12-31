using System.Collections;
using System.Data;
using System.Data.Common;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace Elsa.Persistence.EntityFrameworkCore;

/// <summary>
/// Makes commands on SQL Server and MySQL behave as they do on PostgreSQL and SQLite: a cancelled one ends at once with an
/// <see cref="OperationCanceledException"/>, and a large value takes a time in proportion to its size.
/// <see cref="EfRelationalProviderBinding"/> adds it to every binding of those databases.
/// </summary>
/// <remarks>
/// <para>
/// <b>Cancellation.</b> SqlClient reports a cancelled command as an ordinary <c>SqlException</c>. Connector/NET does not look at the token while
/// it waits for the server, such as for a row that another transaction holds, so the interceptor cancels the command on the server.
/// And when it is cancelled while it opens a connection, it throws at whoever cancels, such as a host that stops.
/// </para>
/// <para>
/// <b>Large values.</b> When a row is larger than a network packet, SqlClient's <c>ReadAsync</c> starts the row again for every packet that
/// arrives (dotnet/SqlClient#593). With version 7.0.2, 8 MB takes 800 ms, and 45 ms with <c>Read</c>. The driver has a faster asynchronous
/// reader, but it is off by default and applies to the whole process, so it is the application's choice. So the interceptor reads rows with
/// <c>Read</c>. Waiting for the answer to a statement stays asynchronous. A result that fits in one packet is then already in memory. For a
/// larger one, a thread waits while the rest arrives.
/// </para>
/// </remarks>
internal sealed class EfServerDriverInterceptor : DbCommandInterceptor, IDbConnectionInterceptor
{
    private static readonly EfServerDriverInterceptor Instance = new();

    private readonly ConditionalWeakTable<DbCommand, Cancellation> _running = new();

    private EfServerDriverInterceptor()
    {
    }

    /// <summary>Adds the interceptor to <paramref name="builder"/> unless its options already carry it.</summary>
    public static void EnsureAdded(DbContextOptionsBuilder builder)
    {
        if (builder.Options.FindExtension<CoreOptionsExtension>()?.Interceptors?.Contains(Instance) != true)
            builder.AddInterceptors(Instance);
    }

    async ValueTask<InterceptionResult> IDbConnectionInterceptor.ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData,
        InterceptionResult result, CancellationToken cancellationToken)
    {
        using var opening = new CancellationTokenSource();
        await using var cancellation = cancellationToken.Register(() =>
        {
            try { opening.Cancel(); }
            catch (AggregateException) { }
        });
        try
        {
            await connection.OpenAsync(opening.Token);
        }
        catch (Exception error) when (cancellationToken.IsCancellationRequested)
        {
            throw Cancelled(error, cancellationToken);
        }
        return InterceptionResult.Suppress();
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Watch(command, cancellationToken);
        return new(result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<object> result, CancellationToken cancellationToken = default)
    {
        Watch(command, cancellationToken);
        return new(result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Watch(command, cancellationToken);
        return new(result);
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader? result,
        CancellationToken cancellationToken = default) => result is null
            // Connector/NET returns no reader for a cancelled command. EF passes this on to CommandFailedAsync.
            ? throw Cancelled(null, cancellationToken)
            : new(new Reader(result, TakeCancellation(command)));

    public override async ValueTask<object?> ScalarExecutedAsync(DbCommand command, CommandExecutedEventData eventData, object? result,
        CancellationToken cancellationToken = default)
    {
        await EndAsync(command);
        return result;
    }

    public override async ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result,
        CancellationToken cancellationToken = default)
    {
        await EndAsync(command);
        return result;
    }

    public override Task CommandCanceledAsync(DbCommand command, CommandEndEventData eventData, CancellationToken cancellationToken = default) =>
        FailAsync(command, null, cancellationToken);

    public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default) =>
        FailAsync(command, eventData.Exception, cancellationToken);

    private async Task FailAsync(DbCommand command, Exception? error, CancellationToken token)
    {
        await EndAsync(command);
        // Takes the place of what the driver threw.
        if (token.IsCancellationRequested) throw Cancelled(error, token);
    }

    private static OperationCanceledException Cancelled(Exception? error, CancellationToken token) => new("The call to the database was cancelled.", error, token);

    private void Watch(DbCommand command, CancellationToken token)
    {
        if (token.CanBeCanceled) _running.AddOrUpdate(command, new(command, token));
    }

    private ValueTask EndAsync(DbCommand command) => TakeCancellation(command)?.DisposeAsync() ?? ValueTask.CompletedTask;

    private Cancellation? TakeCancellation(DbCommand command)
    {
        if (_running.TryGetValue(command, out var cancellation)) _running.Remove(command);
        return cancellation;
    }

    private sealed class Cancellation : IDisposable, IAsyncDisposable
    {
        private readonly CancellationTokenRegistration _registration;
        private Task _cancel = Task.CompletedTask;

        // Connector/NET cancels on a connection of its own and waits for the answer.
        internal Cancellation(DbCommand command, CancellationToken token) =>
            _registration = token.Register(() => _cancel = Task.Run(() =>
            {
                try { command.Cancel(); }
                catch (Exception) { } // What the command itself reports is the outcome.
            }));

        public void Dispose()
        {
            _registration.Dispose();
            _cancel.Wait();
        }

        public async ValueTask DisposeAsync()
        {
            await _registration.DisposeAsync();
            // Otherwise it could still end the next command of the connection.
            await _cancel;
        }
    }

    private sealed class Reader(DbDataReader reader, Cancellation? cancellation) : DbDataReader
    {
        public override int Depth => reader.Depth;
        public override int FieldCount => reader.FieldCount;
        public override int VisibleFieldCount => reader.VisibleFieldCount;
        public override bool HasRows => reader.HasRows;
        public override bool IsClosed => reader.IsClosed;
        public override int RecordsAffected => reader.RecordsAffected;
        public override object this[int ordinal] => reader[ordinal];
        public override object this[string name] => reader[name];

        public override bool Read() => reader.Read();
        public override bool NextResult() => reader.NextResult();

        public override Task<bool> ReadAsync(CancellationToken cancellationToken)
        {
            try
            {
                return Task.FromResult(reader.Read());
            }
            catch (DbException error) when (cancellationToken.IsCancellationRequested)
            {
                throw Cancelled(error, cancellationToken);
            }
        }

        // The next statement of a batch can wait for the server just like the first one.
        public override async Task<bool> NextResultAsync(CancellationToken cancellationToken)
        {
            try
            {
                return await reader.NextResultAsync(CancellationToken.None);
            }
            catch (DbException error) when (cancellationToken.IsCancellationRequested)
            {
                throw Cancelled(error, cancellationToken);
            }
        }

        public override void Close() => reader.Close();
        public override Task CloseAsync() => reader.CloseAsync();
        protected override void Dispose(bool disposing)
        {
            if (!disposing) return;
            try { reader.Dispose(); }
            finally { cancellation?.Dispose(); }
        }

        public override async ValueTask DisposeAsync()
        {
            try { await reader.DisposeAsync(); }
            finally { if (cancellation is not null) await cancellation.DisposeAsync(); }
        }

        public override bool IsDBNull(int ordinal) => reader.IsDBNull(ordinal);
        public override T GetFieldValue<T>(int ordinal) => reader.GetFieldValue<T>(ordinal);
        public override object GetValue(int ordinal) => reader.GetValue(ordinal);
        public override int GetValues(object[] values) => reader.GetValues(values);
        public override bool GetBoolean(int ordinal) => reader.GetBoolean(ordinal);
        public override byte GetByte(int ordinal) => reader.GetByte(ordinal);
        public override char GetChar(int ordinal) => reader.GetChar(ordinal);
        public override DateTime GetDateTime(int ordinal) => reader.GetDateTime(ordinal);
        public override decimal GetDecimal(int ordinal) => reader.GetDecimal(ordinal);
        public override double GetDouble(int ordinal) => reader.GetDouble(ordinal);
        public override float GetFloat(int ordinal) => reader.GetFloat(ordinal);
        public override Guid GetGuid(int ordinal) => reader.GetGuid(ordinal);
        public override short GetInt16(int ordinal) => reader.GetInt16(ordinal);
        public override int GetInt32(int ordinal) => reader.GetInt32(ordinal);
        public override long GetInt64(int ordinal) => reader.GetInt64(ordinal);
        public override string GetString(int ordinal) => reader.GetString(ordinal);
        public override Stream GetStream(int ordinal) => reader.GetStream(ordinal);
        public override TextReader GetTextReader(int ordinal) => reader.GetTextReader(ordinal);
        public override long GetBytes(int ordinal, long dataOffset, byte[]? buffer, int bufferOffset, int length) =>
            reader.GetBytes(ordinal, dataOffset, buffer, bufferOffset, length);
        public override long GetChars(int ordinal, long dataOffset, char[]? buffer, int bufferOffset, int length) =>
            reader.GetChars(ordinal, dataOffset, buffer, bufferOffset, length);

        public override string GetName(int ordinal) => reader.GetName(ordinal);
        public override int GetOrdinal(string name) => reader.GetOrdinal(name);
        public override Type GetFieldType(int ordinal) => reader.GetFieldType(ordinal);
        public override string GetDataTypeName(int ordinal) => reader.GetDataTypeName(ordinal);
        public override DataTable? GetSchemaTable() => reader.GetSchemaTable();
        public override IEnumerator GetEnumerator() => reader.GetEnumerator();
    }
}
