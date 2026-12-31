using System.Data.Common;
using System.Globalization;
using System.Text.Json;
using Elsa.Workflows.Engine.Persistence.Schema.EntityFrameworkCore.Entities;
using Elsa.Workflows.Engine.Persistence.EntityFrameworkCore;
using Elsa.Workflows.Engine.Persistence.Server;
using Elsa.Workflows.Engine.Persistence.Sqlite;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using MySql.Data.MySqlClient;
using Npgsql;
using SQLitePCL;

namespace Elsa.Workflows.Engine.Model.Checks;

/// <summary>
/// A page costs the same however long the run list, the inbox, the journal and the playback of a workflow are. Instead of plans, this
/// compares the work that the database does: the pages that PostgreSQL and SQL Server touch, the rows that MySQL touches, and the steps that
/// SQLite takes.
/// </summary>
internal static class LongHistoryReadChecks
{
    private const int Rows = HistoryFixture.Rows;
    private const int Limit = HistoryFixture.Limit;
    private const string Composite = "composite";

    internal static async Task<int> RunAsync(bool server)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        var token = deadline.Token;
        var folder = Directory.CreateTempSubdirectory("long-history-");
        try
        {
            var work = new Work();
            var builder = new DbContextOptionsBuilder<EngineDb>().AddInterceptors(work);
            var file = Path.Combine(folder.FullName, "engine.db");
            var options = server
                ? builder.UseServer(ServerDatabase.Connection).Options
                : builder.UseSqlite(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ConnectionString).Options;
            EngineDb Open() => server ? ServerHosting.CreateContext(options, "workflow") : new EngineDb(options);
            if (server) await ProductStore.PrepareAsync(Open, token);
            else await new SqliteEmbeddedFoundation(file, "long-history", "workflow").InstallAsync(token);
            await using (var db = Open()) await WriteAsync(db, server, token);

            await CheckAsync(Open, work, !server ? 5_000 : ServerDatabase.IsPostgreSql ? 100 : 150, token);
            return 0;
        }
        finally { folder.Delete(recursive: true); }
    }

    private static async Task CheckAsync(Func<EngineDb> open, Work work, long most, CancellationToken token)
    {
        await HistoryFixture.CheckPagesAsync(open, CostsAsync, token);
        var reads = new ComposedStore(open).Reads;
        await CostsAsync("the playback", Limit, async () => (await reads.ReadPlaybackAsync(HistoryFixture.Tenant, HistoryFixture.Reference,
            new(Limit, Rows / 2, null, null), token))!.Items.Count);
        await CostsAsync("the playback of a composite activity", Limit, async () => (await reads.ReadPlaybackAsync(HistoryFixture.Tenant, HistoryFixture.Reference,
            new(Limit, Rows / 2, null, Composite) { IncludeDescendants = true }, token))!.Items.Count);

        async Task CostsAsync(string page, int expected, Func<Task<int>> readAsync)
        {
            work.Done = 0;
            var count = await readAsync();
            if (count != expected || work.Done is 0 || work.Done > most)
                throw new InvalidOperationException($"a page of {page} returned {count} rows for {work.Done} units of work, and may cost {most}");
            Console.WriteLine($"ok a page of {page} reads no more than it returns ({work.Done} units of work for {count} rows)");
        }
    }

    /// <summary>One parked workflow with a long history among many finished ones.</summary>
    private static async Task WriteAsync(EngineDb db, bool server, CancellationToken token)
    {
        await using var engine = db.OpenActorContext();
        await engine.Database.OpenConnectionAsync(token);
        if (engine.Database.IsSqlServer()) await engine.Database.ExecuteSqlRawAsync("SET IDENTITY_INSERT elsa_engine_message ON", token);
        engine.AddRange(
            new PlaybackActivityEntity { Actor = HistoryFixture.Actor, Activity = Composite, Sequence = 1, Revision = 1, Observation = "{}", RecordedAt = 1 },
            new PlaybackScopeEntity { Actor = HistoryFixture.Actor, Scope = Composite, Ordinal = 1, Sequence = 2 });
        await HistoryFixture.WriteAsync(db, engine, "workflow", CopyAsync, token);
        await CopyAsync(typeof(PlaybackActivityEntity), "\"Ordinal\" = 0", ("Activity", "'activity-' || i"), ("Ordinal", "i"), ("Sequence", "i + 1"));
        await CopyAsync(typeof(PlaybackScopeEntity), "\"Ordinal\" = 1", ("Ordinal", "i + 1"), ("Sequence", "i + 2"));

        async Task CopyAsync(Type entityType, string template, params (string Column, string Value)[] changes)
        {
            var entity = engine.Model.FindEntityType(entityType)!;
            var columns = entity.GetProperties().Where(property => property.GetComputedColumnSql() is null).Select(property => property.GetColumnName()).ToArray();
            var values = columns.Select(column => changes.FirstOrDefault(change => change.Column == column).Value ?? $"\"{column}\"");
            var numbers = server
                ? $"generate_series(1, {Rows}) AS i"
                : $"(WITH RECURSIVE numbers(i) AS (SELECT 1 UNION ALL SELECT i + 1 FROM numbers WHERE i < {Rows}) SELECT i FROM numbers)";
            await engine.Database.ExecuteSqlRawAsync($"""
                INSERT INTO "{entity.GetTableName()}" ({string.Join(", ", columns.Select(column => $"\"{column}\""))})
                SELECT {string.Join(", ", values)} FROM "{entity.GetTableName()}", {numbers} WHERE {template}
                """, token);
            // A SQLite store never has statistics, so SQLite must choose the right index without them.
            if (server) await engine.Database.ExecuteSqlRawAsync($"ANALYZE \"{entity.GetTableName()}\"", token);
        }
    }

    /// <summary>Counts what the queries of a check cost.</summary>
    private sealed class Work : DbCommandInterceptor, IDbConnectionInterceptor
    {
        private const int Steps = 100;

        internal long Done { get; set; }

        public Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
        {
            if (connection is SqliteConnection { Handle: { } handle }) raw.sqlite3_progress_handler(handle, Steps, _ => { Done += Steps; return 0; }, null);
            return Task.CompletedTask;
        }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData,
            InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (!command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.Ordinal)) return result;
            Done += command switch
            {
                NpgsqlCommand query => await ExplainAsync(query, cancellationToken),
                SqlCommand => await CountAsync(command, "SELECT logical_reads FROM sys.dm_exec_sessions WHERE session_id = @@SPID", cancellationToken),
                MySqlCommand => await CountAsync(command,
                    "SELECT SUM(VARIABLE_VALUE) FROM performance_schema.session_status WHERE VARIABLE_NAME LIKE 'Handler_read%'", cancellationToken),
                _ => 0
            };
            return result;
        }

        private static async Task<long> ExplainAsync(NpgsqlCommand query, CancellationToken token)
        {
            await using var explain = query.Clone();
            explain.CommandText = "EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON) " + query.CommandText;
            using var plan = JsonDocument.Parse((string)(await explain.ExecuteScalarAsync(token))!);
            var root = plan.RootElement[0].GetProperty("Plan");
            return root.GetProperty("Shared Hit Blocks").GetInt64() + root.GetProperty("Shared Read Blocks").GetInt64();
        }

        // Runs the query between two reads of the session's counter. Reading the counter also counts.
        private static async Task<long> CountAsync(DbCommand command, string counter, CancellationToken token)
        {
            await using var count = command.Connection!.CreateCommand();
            count.Transaction = command.Transaction;
            count.CommandText = counter;
            // The first run also counts what the database reads to choose a plan.
            await ReadAsync();
            var before = await SoFarAsync();
            var between = await SoFarAsync();
            await ReadAsync();
            var after = await SoFarAsync();
            return after - between - (between - before);

            async Task<long> SoFarAsync() => Convert.ToInt64(await count.ExecuteScalarAsync(token), CultureInfo.InvariantCulture);

            async Task ReadAsync()
            {
                await using var query = (DbCommand)((ICloneable)command).Clone();
                await using var reader = await query.ExecuteReaderAsync(token);
                while (await reader.ReadAsync(token)) { }
            }
        }
    }
}
